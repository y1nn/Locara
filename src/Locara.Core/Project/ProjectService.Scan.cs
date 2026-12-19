using System.Text.Json;

namespace Locara.Core;

public sealed record UnrealAesScanNotice(
    int MissingKeyPakCount,
    int InvalidKeyPakCount,
    IReadOnlyList<string> SamplePaths)
{
    public int TotalEncryptedPakCount => MissingKeyPakCount + InvalidKeyPakCount;
    public bool HasIssues => TotalEncryptedPakCount > 0;
}

public sealed partial class ProjectService
{
    /// <summary>
    /// Marks <c>files.hash</c> rows whose resource was lazily skipped (secondary locale / auxiliary data) without
    /// extraction. The prefix guarantees the stored value can never equal a real content hash, so the next scan
    /// that makes the file eligible always extracts it even if its bytes are unchanged.
    /// </summary>
    private const string LazySkippedHashPrefix = "lazy:";

    /// <summary>Resolves the physical disk path of a resource entry for folder sources and standalone single-file sources.</summary>
    internal static string ResolveDiskPath(string sourcePath, string entryPath) =>
        Directory.Exists(sourcePath) ? Path.Combine(sourcePath, entryPath) : sourcePath;

    private static string UnitScope(string scope, string path) => scope.Length == 0 ? path : scope + "\n" + path;

    private HashSet<string> ReadEditedPaths(string scope, CancellationToken cancellation)
    {
        // The resource key includes the selected package, but only the unit ID also includes the source.
        // Active rows belong to the current source. Check historical edits before reusing them after a switch.
        bool multipleSources = HasMultipleSources();
        var paths = store.Query(
            "SELECT DISTINCT path FROM units WHERE (target<>'' OR status<>'pending') AND ($all OR active IN (1,2))",
            r => r.GetString(0), ("$all", !multipleSources)).ToHashSet(StringComparer.Ordinal);
        if (!multipleSources) return paths;

        // A previous source can have many translated rows. Page through them by rowid instead of
        // retaining all their paths, IDs and locators in memory for the duration of this scan.
        const int pageSize = 2048;
        long cursor = 0;
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            var page = store.Query("""
                SELECT rowid,path,id,locator FROM units NOT INDEXED
                WHERE rowid>$cursor AND active=0 AND (target<>'' OR status<>'pending')
                ORDER BY rowid LIMIT $limit
                """, r => (Row: r.GetInt64(0), Path: r.GetString(1), Id: r.GetString(2), Locator: r.GetString(3)),
                ("$cursor", cursor), ("$limit", pageSize));
            foreach (var row in page)
            {
                if (!paths.Contains(row.Path) && row.Id == Identity.UnitId(UnitScope(scope, row.Path), row.Locator))
                    paths.Add(row.Path);
            }
            if (page.Count < pageSize) break;
            cursor = page[^1].Row;
        }
        return paths;
    }

    public ScanResult Scan(string? password = null, CancellationToken cancellation = default) =>
        ScanCore(password, cancellation);

    private sealed record ScoutChanges(Dictionary<string, bool> Selection, Dictionary<string, string> Modes,
        Dictionary<string, ExtractionRule?> Rules, Action Publish);

    private ScanResult ScanCore(string? password, CancellationToken cancellation, ScoutChanges? scout = null)
    {
        string source = settings.Source;
        if (string.IsNullOrWhiteSpace(source)) throw new InvalidOperationException("Choose a source before scanning.");
        if (scout == null) EnsureCatalogSelected();
        string engine = settings.Engine;
        string scope = settings.SourceScope;
        string scanVersion = settings.ScanVersion;
        var input = CurrentSource(cancellation, scout == null ? null : settings.ScannedPackage);
        using var resources = Open(input, password, cancellation);
        var profile = Engines.Resolve(engine, resources.Entries.Select(entry => entry.Path).ToList(), input.Path);
        bool rpgDataAtRoot = profile.Name == "rpgmaker" && Engines.RpgDataAtRoot(input.Path);
        var diagnostics = new List<Diagnostic>();
        var advisories = new List<Diagnostic>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var previous = store.Query("SELECT path,hash,format FROM files WHERE active=1",
            reader => (Path: reader.GetString(0), Hash: reader.GetString(1), Format: reader.GetString(2)))
            .ToDictionary(row => row.Path, StringComparer.Ordinal);
        bool sameSource = settings.ScannedSource == source && settings.ScannedEngine == profile.Name
            && settings.ScannedPackage == input.Package && settings.ExtractionRevision == ExtractionRevision;
        var priorAdvisories = (sameSource ? settings.ReadScanAdvisories() : [])
            .ToLookup(item => item.Path, StringComparer.Ordinal);
        var fileSelection = scout?.Selection ?? settings.LoadFileSelection(input.Package);
        var userEditedPaths = ReadEditedPaths(scope, cancellation);
        bool earlyHasPrimaryPathLocale = resources.Entries.Any(e =>
            !Engines.IsEngineInternalMetadata(e.Path)
            && Formats.For(e.Path) is { } f
            && f is not UnityBundleFormat
            && LocaleClassifier.IsPrimaryLocaleSource(input.Key(e.Path)));

        var lazySkippedSecondary = new List<(string Path, string Hash, string FormatName, string Locale)>();
        var lazySkippedAuxiliary = new List<(string Path, string Hash, string FormatName)>();
        var changes = new List<ScanChange>();
        var (primaryCandidates, auxiliaryCandidates) = DiscoverScanCandidates(
            input, resources, fileSelection, userEditedPaths, cancellation);

        void ProcessCandidate(ResourceEntry resource, IFormatHandler format, string path, bool allowLazyAuxiliary)
        {
            cancellation.ThrowIfCancellationRequested();
            try
            {
                if (earlyHasPrimaryPathLocale
                    && format is not UnityBundleFormat and not StarTruckerCatalog
                    && LocaleClassifier.ExtractPathLocale(path) is { } earlyLocale
                    && !LocaleClassifier.IsEnglishLocaleCode(earlyLocale)
                    && !(fileSelection.TryGetValue(path, out bool explicitInc) && explicitInc)
                    && !userEditedPaths.Contains(path))
                {
                    string lazyHash = resource.Hash(cancellation);
                    lazySkippedSecondary.Add((path, lazyHash, format.Name, earlyLocale));
                    seen.Add(path);
                    return;
                }

                if (allowLazyAuxiliary)
                {
                    string lazyHash = resource.Hash(cancellation);
                    lazySkippedAuxiliary.Add((path, lazyHash, format.Name));
                    seen.Add(path);
                    return;
                }

                LocalizationProviderRegistry.TryGetByName(format.Name, out var provider);
                bool streamedAccess = provider?.Metadata.UsesStreamedFileAccess == true && !input.IsArchive;
                string diskPath = ResolveDiskPath(input.Path, resource.Path);
                string hash;
                byte[]? bytes = null;
                if (streamedAccess)
                {
                    hash = resource.Hash(cancellation);
                }
                else
                {
                    bytes = resource.Read(cancellation);
                    hash = Identity.Hash(bytes);
                }
                if (format is UnrealStringTableFormat && !input.IsArchive)
                    hash = UnrealStringTableFormat.ComputePairFingerprint(diskPath, hash, cancellation);
                var oldFile = previous.GetValueOrDefault(path);
                if (scout?.Rules.ContainsKey(path) == true || !sameSource || oldFile.Hash != hash || oldFile.Format != format.Name)
                {
                    IReadOnlyList<TextSlot> slots = streamedAccess && provider != null
                        ? provider.ExtractFromDisk(diskPath, input.UnrealAesKey, d => advisories.Add(d), cancellation)
                        : Formats.Extract(profile, resource.Path, bytes!, format,
                            scout != null && scout.Rules.TryGetValue(path, out var rule) ? rule : settings.GetExtractionRule(path), rpgDataAtRoot,
                            message => advisories.Add(new(path, message)));
                    if (slots.Select(slot => slot.Locator).Distinct().Count() != slots.Count)
                        throw new InvalidDataException("Ambiguous duplicate text locators.");
                    var legacyLocators = format is StarTruckerCatalog && oldFile.Hash == hash
                        && oldFile.Format == "xml/xliff" ? StarTruckerCatalog.LegacyLocators(bytes!) : null;
                    string? bundleLocale = format is UnityBundleFormat && bytes != null
                        ? UnityBundleFormat.DetectStringTableLocale(bytes) : null;
                    changes.Add(new(path, hash, format, slots, legacyLocators, bundleLocale));
                }
                else advisories.AddRange(priorAdvisories[path]);
                seen.Add(path);
            }
            catch (Exception error) when (error is IOException or FormatException or JsonException
                or InvalidDataException or InvalidOperationException or System.Text.DecoderFallbackException
                or System.Xml.XmlException or YamlDotNet.Core.YamlException or ArgumentException
                or ICSharpCode.SharpZipLib.Zip.ZipException or NotSupportedException)
            {
                diagnostics.Add(new(path, error.Message) { Code = UnrealPakCodec.GetDiagnosticCode(error) });
            }
        }

        // Pass 1: Extract dedicated & explicit-localization files first
        foreach (var item in primaryCandidates)
            ProcessCandidate(item.Resource, item.Format, item.Path, allowLazyAuxiliary: false);

        bool HasEnglishBundle() => changes.Any(c => LocaleClassifier.IsEnglishLocaleCode(c.BundleLocale))
            || seen.Any(p => p.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase)
                && (p.Contains("(en)", StringComparison.OrdinalIgnoreCase)
                    || p.Contains("english", StringComparison.OrdinalIgnoreCase)));

        // Use the same threshold for lazy discovery and the final inclusion decision.
        bool HasDedicatedLocalization(bool englishBundle, bool primaryLocale)
        {
            bool SecondaryPath(string path) => primaryLocale && LocaleClassifier.ExtractPathLocale(path) is { } loc
                && !LocaleClassifier.IsEnglishLocaleCode(loc);

            int humanCount = 0;
            foreach (var change in changes)
            {
                cancellation.ThrowIfCancellationRequested();
                if (!LocaleClassifier.IsDedicatedLocalizationResource(change.Path, change.Format.Name)) continue;
                bool secondary = change.Format is UnityBundleFormat
                    ? englishBundle && change.BundleLocale != null && !LocaleClassifier.IsEnglishLocaleCode(change.BundleLocale)
                    : SecondaryPath(change.Path);
                if (secondary) continue;
                if (change.Quality.Verdict == FileQualityVerdict.Translatable || change.Format is UnityI2Format or StarTruckerCatalog)
                    humanCount += change.Quality.HumanCount;
                if (humanCount >= DedicatedLocalizationMinHumanUnits) return true;
            }

            var changedPaths = changes.Select(c => c.Path).ToHashSet(StringComparer.Ordinal);
            foreach (var (path, info) in previous)
            {
                cancellation.ThrowIfCancellationRequested();
                if (!seen.Contains(path) || changedPaths.Contains(path)) continue;
                if (!LocaleClassifier.IsDedicatedLocalizationResource(path, info.Format)) continue;
                if (info.Format != "unity-bundle" && SecondaryPath(path)) continue;
                humanCount += store.Query("SELECT COUNT(*) FROM units WHERE path=$p AND active IN (1, 2)",
                    r => r.GetInt32(0), ("$p", path))[0];
                if (humanCount >= DedicatedLocalizationMinHumanUnits) return true;
            }
            return false;
        }

        bool earlyHasDedicatedLoc = auxiliaryCandidates.Count > 0
            && HasDedicatedLocalization(HasEnglishBundle(), earlyHasPrimaryPathLocale);

        // Pass 2: Process remaining non-dedicated sidecar/script files
        foreach (var item in auxiliaryCandidates)
            ProcessCandidate(item.Resource, item.Format, item.Path, allowLazyAuxiliary: earlyHasDedicatedLoc);

        // Each candidate is probed independently. ClassifyScanErrors decides whether a failure blocks delivery.
        diagnostics.AddRange(input.FormatDiagnostics);
        if (seen.Count == 0 && diagnostics.Count == 0)
            diagnostics.Add(new(input.Path, EmptyScanMessage(profile.Name, resources.Entries)));

        cancellation.ThrowIfCancellationRequested();
        fileSelection = scout?.Selection ?? settings.LoadFileSelection(input.Package);
        var fileSelectionModes = scout?.Modes ?? settings.LoadFileSelectionModes(input.Package);

        // Compute file & slot text-quality classifications outside the SQLite writer lock so large scans
        // do not block concurrent readers/writers during CPU-intensive classification.
        bool hasEnglishBundle = HasEnglishBundle();
        bool hasPrimaryPathLocale = seen.Any(p => LocaleClassifier.IsPrimaryLocaleSource(p));
        var sampleSourcesByPath = changes.ToDictionary(
            c => c.Path,
            c => (IReadOnlyList<string>)c.Slots.Select(s => s.Source).Take(40).ToList(),
            StringComparer.Ordinal);
        foreach (string path in seen)
        {
            if (sampleSourcesByPath.ContainsKey(path)) continue;
            if (!LocaleClassifier.IsExplicitLocalizationDirectory(path) || LocaleClassifier.ExtractPathLocale(path) != null) continue;
            var prevSamples = store.Query(
                "SELECT source FROM units WHERE path=$p AND active IN (1, 2) ORDER BY locator LIMIT 40",
                r => r.GetString(0), ("$p", path));
            if (prevSamples.Count > 0)
                sampleSourcesByPath[path] = prevSamples;
        }
        var implicitEnglishLocDirs = FindImplicitEnglishLocalizationDirectories(seen, sampleSourcesByPath);

        var policy = new ScanPolicy(fileSelection, userEditedPaths, hasEnglishBundle, hasPrimaryPathLocale,
            HasDedicatedLocalization(hasEnglishBundle, hasPrimaryPathLocale), implicitEnglishLocDirs, sampleSourcesByPath);
        var includedPaths = new HashSet<string>(StringComparer.Ordinal);
        var humanOnlyTechnicalByPath = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var exclusionAdvisories = new List<Diagnostic>();
        foreach (var change in changes)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!policy.ShouldInclude(change, exclusionAdvisories)) continue;
            includedPaths.Add(change.Path);
            if (fileSelectionModes.TryGetValue(change.Path, out string? preMode)
                && string.Equals(preMode, "human", StringComparison.OrdinalIgnoreCase))
            {
                var technicalLocators = new HashSet<string>(StringComparer.Ordinal);
                foreach (var slot in change.Slots)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (TextQualityClassifier.ClassifyEntry(slot.Locator, slot.Source, change.Format.Name) == StringQuality.Technical)
                        technicalLocators.Add(slot.Locator);
                }
                humanOnlyTechnicalByPath[change.Path] = technicalLocators;
            }
        }

        int count;
        store.Execute("BEGIN IMMEDIATE");
        try
        {
            if (settings.Source != source || settings.Engine != engine || settings.SourceScope != scope || settings.ScanVersion != scanVersion)
                throw new InvalidOperationException("Project settings changed. Scan again.");

            scout?.Publish();
            foreach (string path in previous.Keys.Where(path => !seen.Contains(path)))
            {
                cancellation.ThrowIfCancellationRequested();
                store.Execute("UPDATE files SET active=0 WHERE path=$p; UPDATE units SET active=0 WHERE path=$p", ("$p", path));
            }

            foreach (var lazy in lazySkippedSecondary)
            {
                cancellation.ThrowIfCancellationRequested();
                RegisterScannedFile(lazy.Path, LazySkippedHashPrefix + lazy.Hash, lazy.FormatName);
                advisories.Add(new(lazy.Path,
                    $"ملف لغة أخرى ({lazy.Locale}) — استُبعد تلقائياً للاكتفاء باللغة الإنجليزية وتوفير رصيدك؛ يمكنك تفعيله من تبويب «الملفات»."));
            }

            foreach (var lazyAux in lazySkippedAuxiliary)
            {
                cancellation.ThrowIfCancellationRequested();
                RegisterScannedFile(lazyAux.Path, LazySkippedHashPrefix + lazyAux.Hash, lazyAux.FormatName);
            }
            if (lazySkippedAuxiliary.Count > 0)
            {
                advisories.Add(new(input.Path,
                    $"تم تخطي تحليل {lazySkippedAuxiliary.Count:N0} ملف بيانات/برمجة جانبي لتسريع الفحص وحماية رصيدك لوجود ملفات ترجمة رسمية؛ يمكنك تفعيل أي ملف منها من تبويب «الملفات»."));
            }

            advisories.AddRange(exclusionAdvisories);
            foreach (var change in changes)
            {
                cancellation.ThrowIfCancellationRequested();
                StoreScannedChange(change, scope, profile.Name, previous.GetValueOrDefault(change.Path).Hash,
                    includedPaths.Contains(change.Path), humanOnlyTechnicalByPath.GetValueOrDefault(change.Path),
                    advisories, cancellation);
            }

            if (Directory.Exists(source) && diagnostics.Count == 0 && settings.SelectedPackageRaw.Length == 0)
                settings.SelectedPackageRaw = input.Package.Length == 0 ? LooseFiles : input.Package;
            settings.TouchScanVersion();
            settings.ScannedSource = source;
            settings.ScannedEngine = profile.Name;
            settings.ScannedPackage = input.Package;
            count = store.Query("SELECT COUNT(*) FROM units WHERE active=1", reader => reader.GetInt32(0))[0];
            if (seen.Count > 0 && count == 0 && advisories.Count == 0)
            {
                int excludedUnits = store.Query("SELECT COUNT(*) FROM units WHERE active=2", reader => reader.GetInt32(0))[0];
                if (excludedUnits > 0)
                    advisories.Add(new(input.Path,
                        $"جميع الملفات المكتشفة ({seen.Count}) مستبعدة حالياً ({excludedUnits:N0} نص). افتح تبويب «الملفات» لمعاينة العينات أو تحديد ما تريد ترجمته."));
            }
            if (profile.Name == "renpy" && seen.Count > 0
                && resources.Entries.Any(entry => Formats.For(entry.Path) is RenpyFormat)
                && !store.Query("""
                    SELECT EXISTS(SELECT 1 FROM units JOIN files USING(path)
                        WHERE units.active=1 AND files.active=1 AND files.format='renpy-template')
                    """, row => row.GetBoolean(0)).Single())
            {
                advisories.Add(new(input.Path,
                    "لم تُستخرج حوارات من قوالب Ren’Py. إذا كان المدخل ملفات السيناريو الأصلية، ولّد قوالب العربية عبر Generate Translations في SDK المطابق، ثم افحص game/tl/arabic.")
                { Code = DiagnosticCode.RenpyTemplatesMissing });
            }
            settings.WriteScanErrors(diagnostics);
            settings.WriteScanAdvisories(advisories);
            settings.ExtractionRevision = ExtractionRevision;
            cancellation.ThrowIfCancellationRequested();
            store.Execute("COMMIT");
        }
        catch { store.Execute("ROLLBACK"); throw; }

        diagnostics.AddRange(advisories);
        return new(seen.Count, count, diagnostics, input.Package);
    }

    // Old scan records contain only Path and Message. Limit text matching to known legacy failures.
    private static DiagnosticCode AesCode(Diagnostic diagnostic)
    {
        if (diagnostic.Code != DiagnosticCode.Unspecified) return diagnostic.Code;
        string message = diagnostic.Message ?? "";
        if (message.StartsWith("مفتاح تشفير Unreal AES غير مطابق", StringComparison.Ordinal))
            return DiagnosticCode.UnrealAesInvalidKey;
        if (message.StartsWith("حزمة Unreal مشفّرة بمفتاح AES", StringComparison.Ordinal)
            || (message.StartsWith("الملف «", StringComparison.Ordinal)
                && message.Contains("» داخل حزمة Unreal مشفّر بمفتاح AES", StringComparison.Ordinal)))
            return DiagnosticCode.UnrealAesMissingKey;
        return DiagnosticCode.Unspecified;
    }

    public static UnrealAesScanNotice AnalyzeUnrealAesDiagnostics(IEnumerable<Diagnostic>? diagnostics)
    {
        if (diagnostics == null) return new(0, 0, []);
        var packages = new Dictionary<string, DiagnosticCode>(StringComparer.OrdinalIgnoreCase);
        foreach (var diagnostic in diagnostics)
        {
            string path = (diagnostic.Path ?? "").Trim().Replace('\\', '/');
            if (!path.EndsWith(".pak", StringComparison.OrdinalIgnoreCase)) continue;
            var code = AesCode(diagnostic);
            if (code == DiagnosticCode.UnrealAesInvalidKey) packages[path] = code;
            else if (code == DiagnosticCode.UnrealAesMissingKey) packages.TryAdd(path, code);
        }
        int invalid = packages.Values.Count(code => code == DiagnosticCode.UnrealAesInvalidKey);
        var samples = packages.Keys.Select(path => Path.GetFileName(path))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(3).ToArray();
        return new(packages.Count - invalid, invalid, samples);
    }

    public UnrealAesScanNotice GetUnrealAesScanNotice() =>
        settings.ScannedSource.Length == 0 || settings.ScannedSource != settings.Source
            ? new(0, 0, [])
            : AnalyzeUnrealAesDiagnostics(settings.ReadScanErrors());

    public (bool HasActivePot, List<string> SiblingPoPaths) GetGettextPoStatus()
    {
        var poFiles = store.Query(
            "SELECT path FROM files WHERE active=1 AND format='po' ORDER BY path",
            r => r.GetString(0));
        if (poFiles.Count == 0) return (false, []);

        bool hasActivePot = false;
        foreach (string filePath in poFiles)
        {
            if (!LocaleClassifier.IsGettextTemplate(filePath)) continue;
            bool hasActiveUnits = store.Query(
                "SELECT EXISTS(SELECT 1 FROM units WHERE path=$p AND active=1)",
                r => r.GetBoolean(0),
                ("$p", filePath)).Single();
            if (hasActiveUnits) { hasActivePot = true; break; }
        }
        if (!hasActivePot) return (false, []);
        var siblings = poFiles
            .Where(p => !LocaleClassifier.IsGettextTemplate(p))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return (true, siblings);
    }

    public IReadOnlyList<FileQualitySummary> ScannedFiles()
    {
        var files = store.Query("SELECT path, format FROM files WHERE active=1 ORDER BY path",
            r => (Path: r.GetString(0), Format: r.GetString(1)));
        if (files.Count == 0) return [];

        string package = settings.ScannedPackage;
        var explicitSelection = settings.LoadFileSelection(package);
        var selectionModes = settings.LoadFileSelectionModes(package);

        var unitsByFile = new Dictionary<string, List<(string Locator, string Source, string Context, string Status, int Active)>>(StringComparer.Ordinal);
        foreach (var row in store.Query("""
            SELECT path, locator, source, context, status, active FROM units
            WHERE active IN (1, 2)
            ORDER BY path, locator
            """, r => (Path: r.GetString(0), Locator: r.GetString(1), Source: r.GetString(2), Context: r.GetString(3), Status: r.GetString(4), Active: r.GetInt32(5))))
        {
            if (!unitsByFile.TryGetValue(row.Path, out var list))
            {
                list = [];
                unitsByFile[row.Path] = list;
            }
            list.Add((row.Locator, row.Source, row.Context, row.Status, row.Active));
        }

        static string? ExtractBundleLocale(string filePath, List<(string Locator, string Source, string Context, string Status, int Active)> rows)
        {
            foreach (var r in rows)
            {
                int open = r.Context.LastIndexOf('(');
                int close = r.Context.LastIndexOf(')');
                if (open >= 0 && close > open + 1)
                {
                    string code = r.Context[(open + 1)..close].Trim();
                    if (code.Length is >= 2 and <= 12) return code;
                }
            }
            int po = filePath.LastIndexOf('(');
            int pc = filePath.LastIndexOf(')');
            if (po >= 0 && pc > po + 1)
            {
                string code = filePath[(po + 1)..pc].Trim();
                if (code.Length is >= 2 and <= 12) return code;
            }
            return null;
        }

        bool hasEnglishBundle = files.Any(f => f.Format == "unity-bundle"
            && LocaleClassifier.IsEnglishLocaleCode(ExtractBundleLocale(f.Path, unitsByFile.GetValueOrDefault(f.Path) ?? [])));
        bool hasPrimaryPathLocale = files.Any(f => f.Format != "unity-bundle" && LocaleClassifier.IsPrimaryLocaleSource(f.Path));
        var sampleSourcesByPath = unitsByFile.ToDictionary(
            kv => kv.Key,
            kv => (IReadOnlyList<string>)kv.Value.Select(r => r.Source).Take(40).ToList(),
            StringComparer.Ordinal);
        var implicitEnglishLocDirs = FindImplicitEnglishLocalizationDirectories(
            files.Where(f => f.Format != "unity-bundle").Select(f => f.Path),
            sampleSourcesByPath);

        var classifications = new Dictionary<string, FileClassification>(files.Count, StringComparer.Ordinal);
        int primaryDedicatedHumanUnits = 0;
        foreach (var (filePath, format) in files)
        {
            var rows = unitsByFile.GetValueOrDefault(filePath) ?? [];
            var entries = rows.Select(r => (r.Locator, r.Source)).ToArray();
            var c = TextQualityClassifier.ClassifyFile(filePath, entries, format);
            classifications[filePath] = c;

            if (!LocaleClassifier.IsDedicatedLocalizationResource(filePath, format)) continue;
            bool isSecondary = (format == "unity-bundle" && hasEnglishBundle
                    && ExtractBundleLocale(filePath, rows) is { } bLoc && !LocaleClassifier.IsEnglishLocaleCode(bLoc))
                || (format != "unity-bundle" && hasPrimaryPathLocale
                    && LocaleClassifier.ExtractPathLocale(filePath) is { } pLoc && !LocaleClassifier.IsEnglishLocaleCode(pLoc));
            if (isSecondary) continue;
            if (c.Verdict == FileQualityVerdict.Translatable || format is "unity-i2" or "star-trucker-catalog")
                primaryDedicatedHumanUnits += c.HumanCount;
        }
        bool hasPrimaryDedicatedLoc = primaryDedicatedHumanUnits >= DedicatedLocalizationMinHumanUnits;

        var result = new List<FileQualitySummary>(files.Count);
        foreach (var (filePath, format) in files)
        {
            var rows = unitsByFile.GetValueOrDefault(filePath) ?? [];
            int total = rows.Count;
            int pending = 0, translated = 0, approved = 0, activeOne = 0;
            foreach (var (_, _, _, status, active) in rows)
            {
                if (active == 1) activeOne++;
                if (status == "pending") pending++;
                else if (status == "approved") approved++;
                else if (status is "translated" or "imported") translated++;
            }

            var classification = classifications[filePath];
            var verdict = classification.Verdict;
            string reason = classification.Reason;
            if (format == "unity-bundle" && hasEnglishBundle
                && ExtractBundleLocale(filePath, rows) is { } bundleLoc && !LocaleClassifier.IsEnglishLocaleCode(bundleLoc))
            {
                verdict = FileQualityVerdict.SecondaryLanguage;
                reason = $"حزمة لغة إضافية ({bundleLoc}) — مستبعدة افتراضياً للاكتفاء بالإنجليزية وتوفير رصيدك.";
            }
            else if (format != "unity-bundle"
                && (hasPrimaryPathLocale || implicitEnglishLocDirs.Contains(GetNormalizedParentDirectory(filePath)))
                && LocaleClassifier.ExtractPathLocale(filePath) is { } pathLocale && !LocaleClassifier.IsEnglishLocaleCode(pathLocale))
            {
                verdict = FileQualityVerdict.SecondaryLanguage;
                reason = $"ملف لغة إضافية ({pathLocale}) — مستبعد افتراضياً للاكتفاء بالإنجليزية وتوفير رصيدك.";
            }
            else if (format != "unity-bundle"
                && LocaleClassifier.ExtractPathLocale(filePath) == null
                && implicitEnglishLocDirs.Contains(GetNormalizedParentDirectory(filePath))
                && sampleSourcesByPath.TryGetValue(filePath, out var neutralSamples)
                && LooksLikeNonEnglishSample(neutralSamples))
            {
                verdict = FileQualityVerdict.SecondaryLanguage;
                reason = "ملف لغة إضافية (محتوى غير إنجليزي) — مستبعد افتراضياً للاكتفاء بالإنجليزية وتوفير رصيدك.";
            }
            else if ((verdict != FileQualityVerdict.Technical || total == 0)
                && hasPrimaryDedicatedLoc
                && !LocaleClassifier.IsDedicatedLocalizationResource(filePath, format)
                && !(LocaleClassifier.IsExplicitLocalizationDirectory(filePath) && verdict == FileQualityVerdict.Translatable))
            {
                verdict = FileQualityVerdict.AuxiliaryData;
                reason = total == 0
                    ? "ملف بيانات/إعدادات جانبي — تم تخطي تحليله لتسريع الفحص لوجود ملفات ترجمة رسمية في المشروع؛ فعّل الملف من مربع التضمين لاستخراج نصوصه فوراً."
                    : "ملف بيانات/إعدادات جانبي — توجد ملفات ترجمة رسمية مخصّصة في المشروع، لذا استُبعد تلقائياً لحماية اللعبة وتوفير رصيدك؛ يمكنك تفعيله عند الحاجة.";
            }
            else if (LocalizationProviderRegistry.GetScanReason(filePath, format) is { } providerReason)
            {
                reason = providerReason;
            }

            bool included = total > 0
                ? activeOne > 0
                : (explicitSelection.TryGetValue(filePath, out bool saved) ? saved : verdict == FileQualityVerdict.Translatable);
            bool humanOnly = included
                && selectionModes.TryGetValue(filePath, out string? mode)
                && string.Equals(mode, "human", StringComparison.OrdinalIgnoreCase);

            result.Add(new FileQualitySummary(
                filePath, format, total, pending, translated, approved,
                classification.HumanCount, classification.TechnicalCount, classification.TechnicalRatio,
                verdict, reason, classification.Samples, included, activeOne, humanOnly));
        }

        return result
            .OrderByDescending(f => f.Included)
            .ThenBy(f => f.Verdict switch
            {
                FileQualityVerdict.Translatable => 0,
                FileQualityVerdict.Mixed => 1,
                FileQualityVerdict.AuxiliaryData => 2,
                FileQualityVerdict.SecondaryLanguage => 3,
                _ => 4
            })
            .ThenByDescending(f => LocaleClassifier.IsDedicatedLocalizationResource(f.Path, f.Format))
            .ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public void SetFileIncluded(string resourcePath, bool included, bool humanOnly = false, string? password = null)
    {
        if (!included || !humanOnly)
        {
            SetFilesIncluded(new Dictionary<string, bool>(StringComparer.Ordinal) { [resourcePath] = included }, password);
            return;
        }
        string package = settings.ScannedPackage;
        bool needsOnDemandExtract = false;
        store.Execute("BEGIN IMMEDIATE");
        try
        {
            var saved = settings.LoadFileSelection(package);
            var modes = settings.LoadFileSelectionModes(package);
            saved[resourcePath] = true;
            modes[resourcePath] = "human";

            string format = store.Query("SELECT format FROM files WHERE path=$p AND active=1",
                r => r.GetString(0), ("$p", resourcePath)).FirstOrDefault() ?? "";
            var rows = store.Query(
                "SELECT id, locator, source, target, status, active FROM units WHERE path=$p AND active IN (1, 2)",
                r => (Id: r.GetString(0), Locator: r.GetString(1), Source: r.GetString(2), Target: r.GetString(3), Status: r.GetString(4), Active: r.GetInt32(5)),
                ("$p", resourcePath));
            if (rows.Count == 0 && format.Length > 0)
            {
                store.Execute("UPDATE files SET hash='' WHERE path=$p", ("$p", resourcePath));
                needsOnDemandExtract = true;
            }
            foreach (var row in rows)
            {
                bool keepActive = row.Target.Length > 0
                    || row.Status != "pending"
                    || TextQualityClassifier.ClassifyEntry(row.Locator, row.Source, format) != StringQuality.Technical;
                int desired = keepActive ? 1 : 2;
                if (row.Active != desired)
                    store.Execute("UPDATE units SET active=$a WHERE id=$id", ("$a", desired), ("$id", row.Id));
            }

            settings.SaveFileSelection(package, saved);
            settings.SaveFileSelectionModes(package, modes);
            settings.TouchScanVersion();
            store.Execute("COMMIT");
        }
        catch { store.Execute("ROLLBACK"); throw; }

        if (needsOnDemandExtract)
            Scan(password);
    }

    public void SetFilesIncluded(IReadOnlyDictionary<string, bool> selections, string? password = null)
    {
        if (selections.Count == 0) return;
        string package = settings.ScannedPackage;
        bool needsOnDemandExtract = false;
        store.Execute("BEGIN IMMEDIATE");
        try
        {
            var saved = settings.LoadFileSelection(package);
            var modes = settings.LoadFileSelectionModes(package);
            bool anyChanged = false;
            foreach (var (path, included) in selections)
            {
                saved[path] = included;
                modes.Remove(path);
                if (included)
                {
                    bool wasLazySkipped = store.Query(
                        "SELECT EXISTS(SELECT 1 FROM files WHERE path=$p AND active=1 AND hash LIKE $lazy || '%') OR (EXISTS(SELECT 1 FROM files WHERE path=$p AND active=1) AND NOT EXISTS(SELECT 1 FROM units WHERE path=$p AND active IN (1, 2)))",
                        r => r.GetBoolean(0), ("$p", path), ("$lazy", LazySkippedHashPrefix)).Single();
                    if (wasLazySkipped)
                    {
                        store.Execute("UPDATE files SET hash='' WHERE path=$p", ("$p", path));
                        needsOnDemandExtract = true;
                    }
                }
                int fromActive = included ? 2 : 1;
                int toActive = included ? 1 : 2;
                store.Execute("UPDATE units SET active=$to WHERE path=$p AND active=$from",
                    ("$to", toActive), ("$p", path), ("$from", fromActive));
                anyChanged = true;
            }
            if (anyChanged)
            {
                settings.SaveFileSelection(package, saved);
                settings.SaveFileSelectionModes(package, modes);
                settings.TouchScanVersion();
            }
            store.Execute("COMMIT");
        }
        catch { store.Execute("ROLLBACK"); throw; }

        if (needsOnDemandExtract)
            Scan(password);
    }

    public IReadOnlyList<FileSchemaCluster> BuildSchemaClusters()
    {
        var files = ScannedFiles();
        if (files.Count == 0) return [];
        var entriesByFile = new Dictionary<string, List<(string Locator, string Source)>>(StringComparer.Ordinal);
        foreach (var row in store.Query("""
            SELECT path, locator, source FROM units
            WHERE active IN (1, 2)
            ORDER BY path, locator
            """, r => (Path: r.GetString(0), Locator: r.GetString(1), Source: r.GetString(2))))
        {
            if (!entriesByFile.TryGetValue(row.Path, out var list))
            {
                list = [];
                entriesByFile[row.Path] = list;
            }
            list.Add((row.Locator, row.Source));
        }
        var readonlyMap = entriesByFile.ToDictionary(
            kv => kv.Key,
            kv => (IReadOnlyList<(string Locator, string Source)>)kv.Value,
            StringComparer.Ordinal);
        return SchemaClusterer.Build(files, readonlyMap);
    }

    public ScoutApplyResult ApplyScoutPlan(
        ScoutPlan plan,
        IReadOnlySet<string>? selectedClusterIds = null,
        string? password = null,
        CancellationToken cancellation = default) =>
        ApplyScoutPlan(plan, selectedClusterIds, password, cancellation, null);

    public ScoutApplyResult ApplyScoutPlan(ScoutPlan plan, IReadOnlySet<string>? selectedClusterIds,
        string? password, CancellationToken cancellation, (string Source, string Package, string Version)? expected)
    {
        var clustersById = plan.AnalyzedClusters.ToDictionary(c => c.ClusterId, StringComparer.Ordinal);
        cancellation.ThrowIfCancellationRequested();
        int appliedClusters = 0, includedFiles = 0, excludedFiles = 0, ruleFiles = 0;
        long DataVersion() => store.Query("PRAGMA data_version", row => row.GetInt64(0)).Single();
        long baseline = DataVersion();
        var affected = new HashSet<string>(StringComparer.Ordinal);
        var rules = new Dictionary<string, ExtractionRule?>(StringComparer.Ordinal);
        string package = settings.ScannedPackage;
        if (expected is { } scope && scope != (store.Info.Source, package, settings.ScanVersion))
            throw new InvalidOperationException("Scan changed. Run Scout again.");
        var saved = settings.LoadFileSelection(package);
        var modes = settings.LoadFileSelectionModes(package);

        foreach (var rec in plan.Recommendations)
        {
            cancellation.ThrowIfCancellationRequested();
            if (selectedClusterIds != null && !selectedClusterIds.Contains(rec.ClusterId))
                continue;
            if (!clustersById.TryGetValue(rec.ClusterId, out var cluster))
                continue;
            appliedClusters++;

            if (rec.Action == "exclude")
            {
                foreach (string path in cluster.FilePaths)
                {
                    saved[path] = false;
                    modes.Remove(path);
                    affected.Add(path);
                    excludedFiles++;
                }
            }
            else if (rec.Action == "include_all")
            {
                foreach (string path in cluster.FilePaths)
                {
                    saved[path] = true;
                    modes.Remove(path);
                    var existingRule = settings.GetExtractionRule(path);
                    if (existingRule?.FieldPatterns is { Length: > 0 })
                    {
                        var cleared = existingRule with { FieldPatterns = null };
                        bool empty = cleared.Key == null && cleared.Source == null && cleared.Target == null
                            && cleared.Sheet == null && (cleared.Fields == null || cleared.Fields.Length == 0);
                        rules[path] = empty ? null : cleared;
                    }
                    affected.Add(path);
                    includedFiles++;
                }
            }
            else if (rec.Action == "include_fields" && rec.FieldPatterns.Count > 0)
            {
                string[] patterns = rec.FieldPatterns.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                foreach (string path in cluster.FilePaths)
                {
                    saved[path] = true;
                    modes.Remove(path);
                    var existing = settings.GetExtractionRule(path);
                    var updated = (existing ?? new ExtractionRule()) with { FieldPatterns = patterns };
                    string serialized = JsonSerializer.Serialize(updated);
                    if (settings.GetExtractionRuleRaw(path) != serialized)
                    {
                        rules[path] = updated;
                    }
                    affected.Add(path);
                    ruleFiles++;
                    includedFiles++;
                }
            }
        }

        void Publish()
        {
            if (DataVersion() != baseline) throw new InvalidOperationException("Project changed. Run Scout again.");
            foreach (string path in affected)
            {
                cancellation.ThrowIfCancellationRequested();
                store.Execute("UPDATE units SET active=$state WHERE path=$p AND active IN (1,2)",
                    ("$state", saved[path] ? 1 : 2), ("$p", path));
            }
            foreach (var (path, rule) in rules)
                settings.SetExtractionRuleRaw(path, rule == null ? "" : JsonSerializer.Serialize(rule));
            if (appliedClusters == 0) return;
            settings.SaveFileSelection(package, saved);
            settings.SaveFileSelectionModes(package, modes);
            settings.TouchScanVersion();
        }

        bool rescan = rules.Count > 0 || affected.Any(path => saved[path] && store.Query(
            "SELECT EXISTS(SELECT 1 FROM files WHERE path=$p AND active=1 AND hash LIKE $lazy || '%')",
            row => row.GetBoolean(0), ("$p", path), ("$lazy", LazySkippedHashPrefix)).Single());
        int activeUnits;
        if (rescan)
            activeUnits = ScanCore(password, cancellation, new(saved, modes, rules, Publish)).Units;
        else
        {
            store.Execute("BEGIN IMMEDIATE");
            try
            {
                Publish();
                activeUnits = store.Query("SELECT COUNT(*) FROM units WHERE active=1", r => r.GetInt32(0))[0];
                cancellation.ThrowIfCancellationRequested();
                store.Execute("COMMIT");
            }
            catch { store.Execute("ROLLBACK"); throw; }
        }
        return new ScoutApplyResult(appliedClusters, includedFiles, excludedFiles, ruleFiles, activeUnits);
    }

    public DeploymentAdvice AnalyzeDeployment(string? password = null, CancellationToken cancellation = default) =>
        DeploymentAdvisor.Analyze(Capabilities(password, cancellation), ScannedFiles());

    private void RegisterScannedFile(string path, string hash, string format)
    {
        store.Execute("UPDATE units SET active=0 WHERE path=$p", ("$p", path));
        store.Execute("""
            INSERT INTO files(path,hash,format,snapshot) VALUES($p,$h,$f,X'')
            ON CONFLICT(path) DO UPDATE SET hash=$h,format=$f,snapshot=X'',active=1
            """, ("$p", path), ("$h", hash), ("$f", format));
    }

    private void StoreScannedChange(ScanChange change, string scope, string engine, string? previousHash,
        bool included, IReadOnlySet<string>? technicalLocators, List<Diagnostic> advisories, CancellationToken cancellation)
    {
        RegisterScannedFile(change.Path, change.Hash, change.Format.Name);
        var previousUnits = store.Query("""
            SELECT id,path,locator,source,target,context,status,warning,revision,imported
            FROM units WHERE path=$p
            """, ProjectStore.ReadUnit, ("$p", change.Path)).ToDictionary(unit => unit.Id);

        string unitScope = UnitScope(scope, change.Path);
        var matched = change.Format is StarTruckerCatalog && previousHash != null
            ? new HashSet<string>(StringComparer.Ordinal) : null;
        foreach (var slot in change.Slots)
        {
            cancellation.ThrowIfCancellationRequested();
            string id = Identity.UnitId(unitScope, slot.Locator);
            var oldUnit = previousUnits.GetValueOrDefault(id);
            if (oldUnit == null && change.LegacyLocators?.TryGetValue(slot.Locator, out string? legacy) == true)
            {
                oldUnit = previousUnits.GetValueOrDefault(Identity.UnitId(unitScope, legacy));
                if (oldUnit?.Source == slot.Source) oldUnit.Context = slot.Context;
                else oldUnit = null;
            }
            if (oldUnit != null) matched?.Add(oldUnit.Id);
            bool ambiguous = change.Format is StarTruckerCatalog
                && slot.Locator.StartsWith("duplicate:", StringComparison.Ordinal)
                && previousHash != change.Hash;
            int slotActive = !included
                ? 2
                : ((oldUnit != null && (oldUnit.Target.Length > 0 || oldUnit.Status != "pending"))
                    || technicalLocators == null
                    || !technicalLocators.Contains(slot.Locator))
                    ? 1
                    : 2;
            StoreSlot(id, change.Path, slot, oldUnit, engine, ambiguous, slotActive);
        }
        if (matched != null)
        {
            int unmatched = previousUnits.Values.Count(unit => unit.Target.Length > 0 && !matched.Contains(unit.Id)
                && unit.Id == Identity.UnitId(unitScope, unit.Locator));
            if (unmatched > 0)
                advisories.Add(new(change.Path, $"احتُفظ بـ {unmatched} ترجمة في قاعدة المشروع لتعذّر مطابقة موضعها. استُبعدت من البناء."));
        }
    }

    private void StoreSlot(string id, string path, TextSlot slot, Unit? old, string engine, bool ambiguous = false, int active = 1)
    {
        string imported = string.IsNullOrWhiteSpace(slot.ExistingTarget) ? "" : slot.ExistingTarget;
        string target = old?.Target ?? "";
        string status = old?.Status ?? "pending";
        string warning = old?.Warning ?? "";
        bool importChanged = imported != (old?.ImportedTarget ?? "");
        bool legacyRowContext = slot.Locator.StartsWith("key:", StringComparison.Ordinal)
            && old?.Context.StartsWith("row ", StringComparison.Ordinal) == true && slot.Context == slot.Locator;
        bool meaningChanged = old != null && (old.Source != slot.Source || (old.Context != slot.Context && !legacyRowContext));
        if (target.Length > 0 && (ambiguous || meaningChanged || (importChanged && target != imported && status != "imported")))
        {
            status = "conflict";
            warning = ambiguous ? "تغيّر الكتالوج وهذا المعرّف مكرر. تحقّق من الموضع قبل اعتماد الترجمة."
                : "تغيّر النص أو السياق أو ترجمة الملف. راجع الترجمتين قبل الاعتماد.";
        }
        else if (importChanged && (status == "pending" || status == "imported"))
        {
            target = imported;
            status = imported.Length == 0 ? "pending" : "imported";
        }
        if (status != "conflict")
        {
            warning = target.Length == 0 ? "" : ArabicTextEngine.ValidateTokens(slot.Source, target, engine);
            if (warning.Length > 0 && status == "approved") status = "conflict";
        }
        store.Execute("""
            INSERT INTO units(id,path,locator,source,context,target,status,warning,imported,active)
            VALUES($id,$path,$loc,$src,$ctx,$target,$state,$warning,$import,$active)
            ON CONFLICT(id) DO UPDATE SET source=$src,context=$ctx,target=$target,status=$state,
                warning=$warning,imported=$import,active=$active,revision=units.revision+
                    ($ambiguous OR units.source<>$src OR units.context<>$ctx OR units.target<>$target OR units.status<>$state
                     OR units.warning<>$warning OR units.imported<>$import)
            """, ("$id", id), ("$path", path), ("$loc", slot.Locator), ("$src", slot.Source),
            ("$ctx", slot.Context), ("$target", target), ("$state", status), ("$warning", warning), ("$import", imported),
            ("$active", active), ("$ambiguous", ambiguous));
    }

    private static string GetNormalizedParentDirectory(string resourcePath)
    {
        string norm = LocaleClassifier.StripContainerPrefix(resourcePath);
        int slash = norm.LastIndexOf('/');
        return slash > 0 ? norm[..slash] : "";
    }

    private static HashSet<string> FindImplicitEnglishLocalizationDirectories(
        IEnumerable<string> resourcePaths,
        IReadOnlyDictionary<string, IReadOnlyList<string>> sampleSourcesByPath)
    {
        var nonEnglishCountByDir = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var neutralPathsByDir = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (string path in resourcePaths)
        {
            if (!LocaleClassifier.IsExplicitLocalizationDirectory(path)) continue;
            string dir = GetNormalizedParentDirectory(path);
            string? loc = LocaleClassifier.ExtractPathLocale(path);
            if (loc != null)
            {
                if (!LocaleClassifier.IsEnglishLocaleCode(loc))
                    nonEnglishCountByDir[dir] = nonEnglishCountByDir.GetValueOrDefault(dir) + 1;
            }
            else
            {
                if (!neutralPathsByDir.TryGetValue(dir, out var list))
                {
                    list = [];
                    neutralPathsByDir[dir] = list;
                }
                list.Add(path);
            }
        }

        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (dir, nonEnglishCount) in nonEnglishCountByDir)
        {
            if (nonEnglishCount < 2 || !neutralPathsByDir.TryGetValue(dir, out var neutralPaths))
                continue;
            foreach (string neutralPath in neutralPaths)
            {
                if (sampleSourcesByPath.TryGetValue(neutralPath, out var samples) && LooksLikeEnglishSample(samples))
                {
                    result.Add(dir);
                    break;
                }
            }
        }
        return result;
    }

    private static readonly HashSet<string> NonEnglishAutonyms = new(StringComparer.OrdinalIgnoreCase)
    {
        "Magyar", "Deutsch", "Français", "Español", "Italiano", "Polski", "Türkçe",
        "Português", "Nederlands", "Čeština", "Svenska", "Dansk", "Suomi", "Norsk",
        "Română", "Русский", "Українська", "Български", "Ελληνικά", "日本語", "한국어",
        "中文", "简体中文", "繁體中文", "中国人", "العربية", "עברית", "ไทย", "हिन्दी",
        "Tiếng Việt", "Bahasa Indonesia", "Bahasa Melayu", "Slovenčina", "Hrvatski", "Srpski"
    };

    private static bool LooksLikeEnglishSample(IReadOnlyList<string> samples)
    {
        int checkedCount = 0;
        int asciiLatinOnly = 0;
        foreach (string raw in samples)
        {
            string s = (raw ?? "").Trim();
            if (s.Length == 0) continue;
            if (checkedCount == 0)
            {
                if (s.Equals("English", StringComparison.OrdinalIgnoreCase)
                    || s.StartsWith("English (", StringComparison.OrdinalIgnoreCase))
                    return true;
                if (NonEnglishAutonyms.Contains(s))
                    return false;
            }
            bool hasAsciiLetter = false;
            bool hasNonAsciiLetter = false;
            foreach (char c in s)
            {
                if (char.IsLetter(c))
                {
                    if (c <= 0x7F) hasAsciiLetter = true;
                    else { hasNonAsciiLetter = true; break; }
                }
            }
            if (!hasAsciiLetter && !hasNonAsciiLetter) continue;
            checkedCount++;
            if (hasAsciiLetter && !hasNonAsciiLetter)
                asciiLatinOnly++;
            if (checkedCount >= 40) break;
        }
        return checkedCount >= 3 && asciiLatinOnly * 10 >= checkedCount * 8;
    }

    private static bool LooksLikeNonEnglishSample(IReadOnlyList<string> samples)
    {
        int checkedCount = 0;
        int nonAsciiLetterLines = 0;
        foreach (string raw in samples)
        {
            string s = (raw ?? "").Trim();
            if (s.Length == 0) continue;
            if (checkedCount == 0)
            {
                if (s.Equals("English", StringComparison.OrdinalIgnoreCase)
                    || s.StartsWith("English (", StringComparison.OrdinalIgnoreCase))
                    return false;
                if (NonEnglishAutonyms.Contains(s))
                    return true;
            }
            bool hasAsciiLetter = false;
            bool hasNonAsciiLetter = false;
            foreach (char c in s)
            {
                if (char.IsLetter(c))
                {
                    if (c <= 0x7F) hasAsciiLetter = true;
                    else { hasNonAsciiLetter = true; break; }
                }
            }
            if (!hasAsciiLetter && !hasNonAsciiLetter) continue;
            checkedCount++;
            if (hasNonAsciiLetter)
                nonAsciiLetterLines++;
            if (checkedCount >= 40) break;
        }
        return checkedCount >= 3 && nonAsciiLetterLines * 10 > checkedCount * 2;
    }
}
