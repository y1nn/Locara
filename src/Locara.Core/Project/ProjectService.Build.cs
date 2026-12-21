using System.Text.Json;

namespace Locara.Core;

public enum DraftPreviewStage { Preparing, Building, Validating }

public sealed partial class ProjectService
{
    public BuildResult Build(string destination, bool final = false, string? password = null, CancellationToken cancellation = default,
        PackagePreview? reviewed = null, bool? overlayOnly = null) =>
        BuildSnapshot(destination, final, password, cancellation, reviewed, overlayOnly);

    // Explicit, repeatable output operation. A failed preview cannot roll back a translation.
    public BuildResult? BuildDraftPreview(string? password, CancellationToken cancellation,
        IProgress<DraftPreviewStage>? progress = null)
    {
        progress?.Report(DraftPreviewStage.Preparing);
        var preview = Preview(password: password, cancellation: cancellation);
        if (preview.ChangedFiles.Count == 0) return null;
        cancellation.ThrowIfCancellationRequested();
        progress?.Report(DraftPreviewStage.Building);
        string destination = Path.Combine(store.DirectoryPath, "outputs", "team-" + Guid.NewGuid().ToString("N"));
        var result = BuildSnapshot(destination, false, password, cancellation, preview, overlayOnly: true, progress: progress);
        store.LastOutput = result.Directory;
        return result;
    }

    public PackagePreview Preview(bool final = false, string? password = null, CancellationToken cancellation = default)
    {
        var (source, db) = CaptureBuildState(final, cancellation);
        using var index = Open(source, password, cancellation);
        return Prepare(source, index, db, final, cancellation).Preview;
    }

    /// <summary>
    /// Captures all database state required by Preview/Build inside a short SQLite read snapshot
    /// and immediately releases the transaction so heavy disk staging, hashing, and read-back
    /// verification never block WAL checkpointing or concurrent database writes.
    /// </summary>
    private (Source Source, BuildDbSnapshot Snapshot) CaptureBuildState(bool final, CancellationToken cancellation)
    {
        var source = CurrentSource(cancellation);
        BuildDbSnapshot snapshot;
        List<Unit>? evidence = null;
        store.Execute("BEGIN");
        try
        {
            string projectName = settings.Name;
            string sourceRoot = settings.Source;
            string engine = settings.Engine;
            string scannedSource = settings.ScannedSource;
            string scannedPackage = settings.ScannedPackage;
            string scannedEngine = settings.ScannedEngine;
            string extractionRevision = settings.ExtractionRevision;
            string scanVersion = settings.ScanVersion;
            string gettextPoTarget = settings.GettextPoTarget;
            string targetLanguageSlot = settings.TargetLanguageSlot;
            bool gameMakerShapeArabic = settings.GameMakerShapeArabic;
            bool includeClassicUnityRtlPlugin = settings.IncludeClassicUnityRtlPlugin;
            byte[]? unrealAesKey = settings.ResolveUnrealAesKeyBytes();
            var displayFont = settings.ResolveDisplayFont();
            var unityDisplay = settings.ResolveUnityDisplayOptions();
            var unrealDisplay = settings.ResolveUnrealDisplayOptions();
            var scanErrors = ClassifyScanErrors();

            var fileRows = store.Query(
                "SELECT path,hash,format FROM files WHERE active=1",
                row => (Path: row.GetString(0), Hash: row.GetString(1), Format: row.GetString(2)));
            var scanned = new Dictionary<string, string>(fileRows.Count, StringComparer.Ordinal);
            var scannedFormats = new Dictionary<string, string>(fileRows.Count, StringComparer.Ordinal);
            foreach (var row in fileRows)
            {
                scanned[row.Path] = row.Hash.StartsWith(LazySkippedHashPrefix, StringComparison.Ordinal)
                    ? row.Hash[LazySkippedHashPrefix.Length..]
                    : row.Hash;
                scannedFormats[row.Path] = row.Format;
            }

            var activeUnitFilePaths = store.Query(
                "SELECT DISTINCT path FROM units WHERE active=1",
                row => row.GetString(0)).ToHashSet(StringComparer.Ordinal);
            const string eligible = BuildEligibility;
            var units = store.Query($"""
                SELECT id,path,locator,source,target,context,status,warning,revision,imported FROM units
                WHERE active=1 AND {eligible}
                ORDER BY path,locator
                """, ProjectStore.ReadUnit, ("$preview", !final)).ToLookup(unit => unit.Path, StringComparer.Ordinal);
            // Untranslated sources can corroborate a match, but can never enter the output.
            if (unrealDisplay.AutoDetectActive)
                evidence = store.Query($"SELECT id,path,locator,source,context FROM units WHERE active=1 AND NOT ({eligible})",
                    row => new Unit { Id = row.GetString(0), Path = row.GetString(1), Locator = row.GetString(2),
                        Source = row.GetString(3), Context = row.GetString(4) }, ("$preview", !final));
            int blocked = store.Query(
                "SELECT COUNT(*) FROM units WHERE active=1 AND (status='conflict' OR warning<>'')",
                row => row.GetInt32(0)).Single();

            string rulePrefix = "extraction:" + settings.SourceScope + ":";
            var extractionRules = new Dictionary<string, ExtractionRule>(StringComparer.Ordinal);
            foreach (var (key, value) in store.Query(
                "SELECT key, value FROM settings WHERE key LIKE 'extraction:%' AND value<>''",
                row => (Key: row.GetString(0), Value: row.GetString(1))))
            {
                if (!key.StartsWith(rulePrefix, StringComparison.Ordinal))
                    continue;
                var rule = JsonSerializer.Deserialize<ExtractionRule>(value);
                if (rule != null)
                    extractionRules[key[rulePrefix.Length..]] = rule;
            }

            snapshot = new BuildDbSnapshot(
                projectName, sourceRoot, engine, scannedSource, scannedPackage, scannedEngine,
                extractionRevision, scanVersion, gettextPoTarget, targetLanguageSlot,
                gameMakerShapeArabic, includeClassicUnityRtlPlugin, unrealAesKey,
                displayFont, unityDisplay, unrealDisplay, scanErrors, scanned, scannedFormats,
                activeUnitFilePaths, units, blocked, extractionRules) { Groups = DisplayGroups.Read(store) };
        }
        finally
        {
            store.Execute("ROLLBACK");
        }
        if (evidence != null)
            snapshot = snapshot with
            {
                UnrealDisplay = snapshot.UnrealDisplay.WithDetections(snapshot.Units.SelectMany(group => group), evidence, cancellation)
            };
        return (source with { UnrealAesKey = snapshot.UnrealAesKey }, snapshot);
    }

    private static BuildPlan Prepare(Source source, ResourceIndex index, BuildDbSnapshot db, bool final, CancellationToken cancellation,
        Action<ResourceEntry, byte[]>? stageChange = null,
        Func<ResourceEntry, string>? reserveStreamedRewrite = null,
        Action<ResourceEntry, string>? commitStreamedRewrite = null)
    {
        if (db.SourceRoot != source.Root || db.ScannedSource != source.Root || db.ScannedPackage != source.Package)
            throw new InvalidOperationException("افحص المصدر المحدد قبل البناء.");
        var scanErrors = db.ScanErrors;
        if (scanErrors.Blocking.Count > 0)
            throw new InvalidOperationException("راجع تشخيصات الفحص قبل البناء.");
        var skippedScanErrorPaths = scanErrors.SkippedNonBlocking
            .Select(e => e.Path)
            .ToHashSet(StringComparer.Ordinal);
        var profile = Engines.Resolve(db.Engine, index.Entries.Select(entry => entry.Path).ToList(), source.Path);
        if (profile.Name != db.ScannedEngine)
            throw new InvalidOperationException("تغير ملف تعريف المحرك. أعد الفحص.");
        if (db.ExtractionRevision != ExtractionRevision
            && (profile.Name == "rpgmaker" || index.Entries.Any(entry => Formats.For(entry.Path) is RenpyFormat)))
            throw new InvalidOperationException("تحديث قواعد الاستخراج يتطلب إعادة فحص المصدر قبل البناء.");
        if (index.Entries.Any(entry => source.FormatFor(entry.Path) is StarTruckerCatalog
            && db.ScannedFormats.GetValueOrDefault(source.Key(entry.Path)) != StarTruckerCatalog.Instance.Name))
            throw new InvalidOperationException("أعد فحص كتالوج Star Trucker قبل البناء.");

        var state = new BuildPreparationState(db.BlockedCount, stageChange, reserveStreamedRewrite, commitStreamedRewrite);
        var handlers = new EngineBuildHandlers(source, index, db, profile, state, cancellation);
        bool strictDiagnosticSlot = db.Diagnostic != null && db.TargetLanguageSlot.Length > 0;
        if (strictDiagnosticSlot && handlers.TargetSlot.SavedSlotUnavailable)
            throw DiagnosticSlotUnavailable(db.TargetLanguageSlot);
        int seenScanned = 0;
        var matchedTranslatedPaths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in index.Entries)
        {
            cancellation.ThrowIfCancellationRequested();
            var format = source.FormatFor(entry.Path);
            if (format == null) continue;
            string key = source.Key(entry.Path);
            if (!db.Scanned.ContainsKey(key) && skippedScanErrorPaths.Contains(key))
                continue;
            if (db.Scanned.ContainsKey(key)) seenScanned++;
            var selected = db.Units[key];
            bool hasSelectedUnits = selected.Any();
            if (hasSelectedUnits) matchedTranslatedPaths.Add(key);
            int changesBefore = state.Changes.Count;
            int skipsBefore = state.SkippedUnroutableFiles.Count;
            handlers.PrepareResource(entry, format, key, selected, hasSelectedUnits);
            if (strictDiagnosticSlot && hasSelectedUnits
                && (state.SkippedUnroutableFiles.Count > skipsBefore
                    || (state.Changes.Count == changesBefore && format is not UnrealPakFormat)))
                throw DiagnosticSlotUnavailable(db.TargetLanguageSlot);
        }

        bool archiveCountMismatch = source.IsArchive
            && (handlers.HasTargetSlot ? seenScanned != db.Scanned.Count : state.ExpectedHashes.Count != db.Scanned.Count);
        bool missingTranslatedResource = db.Units.Any(g => !matchedTranslatedPaths.Contains(g.Key));
        if (db.Scanned.Count == 0 || seenScanned == 0 || archiveCountMismatch || missingTranslatedResource)
            throw new InvalidOperationException("تغيرت قائمة الموارد أو لم يُعثر على موارد مدعومة. أعد الفحص.");

        handlers.ApplyCompanionUexpDeliveries();
        handlers.ApplyGettextPotDeliveries();
        handlers.ApplyDeferredUntranslatedSlotFallbacks();
        handlers.ApplyUnrealPatchGroups();
        if (strictDiagnosticSlot && !state.TargetSlotApplied)
            throw DiagnosticSlotUnavailable(db.TargetLanguageSlot);
        handlers.ApplyUnityPostPass();
        if (db.Groups.Digest != null)
            state.AppendNotice("تُطبّق إعدادات المجموعات المخصّصة على الموارد المطابقة.");
        return CreateBuildPlan(source, db, profile, handlers.TargetSlot, state, final);
    }

    private static InvalidOperationException DiagnosticSlotUnavailable(string locale) =>
        new($"لم يمكن وضع كل عينات التشخيص في اللغة «{locale}». / Could not deliver every diagnostic sample to language '{locale}'.");

    private static BuildPlan CreateBuildPlan(Source source, BuildDbSnapshot db, IEngineProfile profile,
        TargetLanguageSlotResolution targetSlot, BuildPreparationState state, bool final)
    {
        string targetLocale = targetSlot.EffectiveSlot.LocaleCode;
        if (targetLocale.Length > 0 && state.TargetSlotApplied)
        {
            string slotLabel = TargetLanguageSlotService.FormatSlotDisplayLabel(targetLocale);
            string slotNote = $"تم حقن التعريب في فتحة لغة «{slotLabel}» مع إبقاء ملفات الإنجليزية الأصلية سليمة دون تعديل — اختر هذه اللغة من إعدادات اللعبة لتظهر العربية.";
            state.AppendNotice(slotNote);
        }
        else if (targetSlot.SavedSlotUnavailable)
        {
            string slotNote = $"فتحة اللغة المحفوظة «{targetSlot.SavedSlot}» غير متاحة في المصدر أو الحزمة الحالية؛ يستخدم البناء اللغة الإنجليزية الأصلية (الوضع الافتراضي).";
            state.AppendNotice(slotNote);
        }
        IReadOnlyList<string> skippedUnroutableOrdered = state.SkippedUnroutableFiles
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();
        if (targetLocale.Length > 0 && skippedUnroutableOrdered.Count > 0)
        {
            string sampleNames = string.Join("، ", skippedUnroutableOrdered.Take(3).Select(Path.GetFileName));
            if (skippedUnroutableOrdered.Count > 3) sampleNames += "…";
            string skipNote = $"تم استثناء {skippedUnroutableOrdered.Count:N0} ملف مشترك/غير قابل للتوجيه ({sampleNames}) لحماية الملفات الأصلية من الاستبدال أثناء استخدام فتحة اللغة الثانوية.";
            state.AppendNotice(skipNote);
        }

        string package = source.IsArchive ? source.OutputPath : "";
        IReadOnlyList<string> changedFiles = state.Changes.Select(change => change.Path).Order(StringComparer.Ordinal).ToList();
        if (source.IsArchive && state.Changes.Count > 0)
            changedFiles = state.ArabicDisplay ? [package, ..StarTruckerDisplay.AssetPaths] : [package];
        var plan = new PackagePreview(package, final, state.Resources, state.Blocked, changedFiles)
        {
            PlayerLocale = targetSlot.SavedSlotUnavailable || (targetLocale.Length > 0 && !state.TargetSlotApplied)
                ? null : targetLocale,
            Notice = state.ArabicDisplay ? $"{state.Notice} · الخط: {db.DisplayFont.DisplayName}" : state.Notice,
            SkippedUnroutableFiles = skippedUnroutableOrdered,
            Fingerprint = Identity.Hash(JsonSerializer.SerializeToUtf8Bytes(WithUnrealFingerprintMetadata(db.UnrealDisplay, new
            {
                source.Root,
                source.Package,
                scan = db.ScanVersion,
                final,
                blocked = state.Blocked,
                arabicDisplay = state.ArabicDisplay,
                i2ArabicUpdated = state.I2ArabicUpdated,
                unityAssetsArabicUpdated = state.UnityAssetsArabicUpdated,
                unityTmpStandalonePatched = state.UnityTmpStandalonePatched,
                unityLooseFontsPatched = state.UnityLooseFontsPatched,
                unityClassicRtlPluginBundled = state.UnityClassicRtlPluginBundled,
                wantClassicRtlPlugin = db.IncludeClassicUnityRtlPlugin,
                gettextPoTarget = db.GettextPoTarget,
                gettextPoDelivered = state.GettextPoDelivered,
                targetLanguageSlot = targetLocale,
                targetSlotApplied = state.TargetSlotApplied,
                skippedUnroutableFiles = skippedUnroutableOrdered,
                displayFont = db.DisplayFont.Id,
                displayGroups = db.Groups.Digest,
                unityWrap = db.UnityDisplay.WrapMode,
                unityFontScale = db.UnityDisplay.FontScale,
                unityShapeArabic = db.UnityDisplay.ShapeArabic,
                gameMakerShapeArabic = db.GameMakerShapeArabic,
                unityContrastBoost = db.UnityDisplay.ContrastBoost,
                unrealArabicMode = db.UnrealDisplay.Mode,
                unrealArabicAnchorUiLeft = db.UnrealDisplay.AnchorUiLeft,
                unrealAesKeyHash = source.UnrealAesKey is { Length: > 0 } k ? Identity.Hash(k) : "",
                notice = state.Notice,
                inputs = db.Scanned.OrderBy(entry => entry.Key, StringComparer.Ordinal),
                changedFiles,
                revisions = db.Units.SelectMany(group => group.Select(unit => new { unit.Id, unit.Revision }))
            })))
        };
        return new(plan, profile, state.ExpectedHashes, state.Changes, state.ArabicDisplay);
    }

    private static object WithUnrealFingerprintMetadata(UnrealArabicDisplayOptions options, object fingerprint)
    {
        if (options.Overrides is { } overrides)
            fingerprint = new { fingerprint, unrealArabicOverrides = new { count = overrides.Count, digest = overrides.Digest } };
        return options.DetectionMetadata is { } detection ? new { fingerprint, unrealArabicDetection = detection } : fingerprint;
    }

    private BuildResult BuildSnapshot(string destination, bool final, string? password, CancellationToken cancellation,
        PackagePreview? reviewed, bool? overlayOnly = null, string? playerLocale = null, DiagnosticSelection? test = null,
        IProgress<DraftPreviewStage>? progress = null)
    {
        destination = Path.GetFullPath(destination);
        var (source, db) = CaptureBuildState(final, cancellation);
        if (test != null) db = test.Apply(db);
        if (playerLocale != null) db = db with { TargetLanguageSlot = playerLocale };
        Identity.RequireNoLinks(destination);
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new IOException("Choose a new output directory for each build.");
        if (Identity.Within(destination, source.Root))
            throw new IOException("Output must be outside the source.");

        string? archiveHash = source.IsArchive ? PackageInstaller.FileHash(source.Path, cancellation) : null;
        using var index = Open(source, password, cancellation);
        string staging = destination + ".building-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(staging);
        try
        {
            Dictionary<string, ResourceEntry> rewrites = new(StringComparer.Ordinal);
            string rewriteDirectory = Path.Combine(staging, "rewrites");
            int streamedCounter = 0;
            var plan = Prepare(source, index, db, final, cancellation,
                stageChange: (resource, bytes) =>
                {
                    Directory.CreateDirectory(rewriteDirectory);
                    string path = Path.Combine(rewriteDirectory, "mem-" + rewrites.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    File.WriteAllBytes(path, bytes);
                    long length = bytes.LongLength;
                    rewrites.Add(resource.Path, new(resource.Path, length, (target, token) =>
                    {
                        using var input = File.OpenRead(path);
                        Containers.Copy(input, target, length, token);
                    }));
                },
                reserveStreamedRewrite: _ =>
                {
                    Directory.CreateDirectory(rewriteDirectory);
                    return Path.Combine(rewriteDirectory, "stream-" + (streamedCounter++).ToString(System.Globalization.CultureInfo.InvariantCulture));
                },
                commitStreamedRewrite: (resource, stagedPath) =>
                {
                    long length = new FileInfo(stagedPath).Length;
                    rewrites.Add(resource.Path, new(resource.Path, length, (target, token) =>
                    {
                        using var input = File.OpenRead(stagedPath);
                        Containers.Copy(input, target, length, token);
                    }));
                });
            if (playerLocale != null && plan.Preview.PlayerLocale != playerLocale)
                throw new NotSupportedException("The selected language could not be applied.");
            if (reviewed != null && plan.Preview.Fingerprint != reviewed.Fingerprint)
                throw new InvalidOperationException("تغيّرت خطة البناء. راجع القائمة وأعد المحاولة.");

            var expected = plan.ExpectedHashes;
            bool useOverlay = !source.IsArchive && Directory.Exists(source.Root)
                && (overlayOnly ?? (plan.Profile.Name is "unity" or "unreal" or "gamemaker"
                    || (rewrites.Count > 0 && index.Entries.Count > 250)));
            List<ResourceEntry> output;
            if (useOverlay)
            {
                output = rewrites.Values.ToList();
            }
            else
            {
                var existingPaths = new HashSet<string>(StringComparer.Ordinal);
                output = new List<ResourceEntry>(index.Entries.Count + rewrites.Count);
                foreach (var resource in index.Entries)
                {
                    existingPaths.Add(resource.Path);
                    if (rewrites.TryGetValue(resource.Path, out var rewrite))
                        output.Add(rewrite);
                    else if (expected.ContainsKey(resource.Path))
                        output.Add(resource);
                    else
                        output.Add(resource with
                        {
                            CopyTo = (target, token) => expected[resource.Path] = resource.CopyAndHash(target, token)
                        });
                }
                foreach (var (path, rewrite) in rewrites)
                {
                    if (!existingPaths.Contains(path))
                        output.Add(rewrite);
                }
            }
            string payload = source.IsArchive ? "archive" : "resources";
            if (source.IsArchive && source.Package.Length == 0) payload = ".";
            string target = Path.Combine(staging, payload, source.IsArchive ? source.OutputPath : "");
            Directory.CreateDirectory(source.IsArchive ? Path.GetDirectoryName(target)! : target);
            source.Adapter.WriteIndexed(target, output, password, cancellation, index);
            progress?.Report(DraftPreviewStage.Validating);
            List<object> manifestFiles = [];
            using (var readBack = source.Adapter.Index(target, password, cancellation))
            {
                if (readBack.Entries.Count != output.Count) throw new IOException("Rebuilt container verification failed.");
                foreach (var entry in readBack.Entries)
                {
                    string hash = entry.Hash(cancellation);
                    if (!expected.TryGetValue(entry.Path, out var hashBeforeWrite) || hash != hashBeforeWrite)
                        throw new IOException("Rebuilt container verification failed: " + entry.Path);
                    manifestFiles.Add(new { path = entry.Path, hash });
                }
            }
            var changes = plan.Changes;
            if (source.IsArchive)
            {
                if (archiveHash != PackageInstaller.FileHash(source.Path, cancellation))
                    throw new IOException("Source archive changed during the build.");
                if (changes.Count > 0) changes = [new(source.OutputPath, archiveHash!, PackageInstaller.FileHash(target, cancellation))];
            }
            var displayFont = db.DisplayFont;
            var unityDisplay = db.UnityDisplay;
            var unrealDisplay = db.UnrealDisplay;
            if (plan.ArabicDisplay)
            {
                var assets = StarTruckerDisplay.WriteAssets(source.Root, Path.Combine(staging, payload), cancellation, displayFont);
                changes.AddRange(assets);
                manifestFiles.AddRange(assets.Select(asset => new { path = asset.Path, hash = asset.LocalizedHash }));
                StarTruckerDisplay.WriteLicense(staging, displayFont);
            }
            if (Directory.Exists(rewriteDirectory)) Directory.Delete(rewriteDirectory, recursive: true);
            if (test != null)
            {
                if (changes.Count == 0 || plan.Preview.Resources.Sum(r => r.Translations) != test.Samples.Length)
                    throw new InvalidOperationException("تعذّر بناء عينة التشخيص لهذا المصدر.");
                test.AppliedLanguageSlot = plan.Preview.PlayerLocale ?? "";
                test.Write(staging, test.AppliedLanguageSlot);
            }
            if (db.Groups.Fonts.Count + db.Groups.Slots.Count > 0)
                foreach (var face in ArabicFontCatalog.BuiltInFonts.Where(f =>
                    db.Groups.Fonts.ContainsValue(f.Id) || db.Groups.Slots.ContainsValue(f.Id)))
                    ArabicFontCatalog.WriteLicense(staging, ArabicFontCatalog.ResolveBilingual(face).Choice);
            PackageInstaller.WriteManifest(staging, new(payload, changes));
            int translated = plan.Preview.Resources.Sum(resource => resource.Translations);
            File.WriteAllText(Path.Combine(staging, "manifest.json"), JsonSerializer.Serialize(new
            {
                project = db.ProjectName,
                engine = plan.Profile.Name,
                mode = test != null ? "diagnostic" : final ? "final" : "preview",
                container = plan.Preview.Package,
                translations = translated,
                verification = test == null ? CreateOutputEvidence(db, plan, final, staging, cancellation) : null,
                files = manifestFiles,
                display = UnrealManifestDisplay(unrealDisplay, new
                {
                    arabic = plan.ArabicDisplay,
                    font = displayFont.DisplayName,
                    unityWrap = unityDisplay.WrapMode,
                    unityFontScale = unityDisplay.FontScale,
                    unityShapeArabic = unityDisplay.ShapeArabic,
                    unityContrastBoost = unityDisplay.ContrastBoost,
                    unrealArabicMode = unrealDisplay.Mode,
                    unrealArabicAnchorUiLeft = unrealDisplay.AnchorUiLeft,
                    notice = plan.Preview.Notice
                }),
                deployment = plan.Profile.Deployment
            }, new JsonSerializerOptions { WriteIndented = true }));
            // A Windows scanner can briefly hold a newly written resource open.
            // Retry only the atomic rename, never rebuild or replace an existing destination.
            for (int attempt = 0; ; attempt++)
            {
                cancellation.ThrowIfCancellationRequested();
                try
                {
                    Directory.Move(staging, destination);
                    break;
                }
                catch (IOException error) when (OperatingSystem.IsWindows() && attempt < 5
                    && ((error.HResult & 0xFFFF) == 5 || FolderContainer.IsSharingViolation(error))
                    && Directory.Exists(staging) && !Path.Exists(destination))
                {
                    cancellation.WaitHandle.WaitOne(50 << attempt);
                    Identity.RequireNoLinks(staging);
                    Identity.RequireNoLinks(destination);
                }
            }
            return new(destination, plan.ArabicDisplay ? changes.Count : output.Count, translated);
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }

    private static object UnrealManifestDisplay(UnrealArabicDisplayOptions options, object properties)
    {
        var display = options.Overrides?.AddMetadata(properties) ?? properties;
        if (options.DetectionMetadata is not { } detection) return display;
        var metadata = JsonSerializer.SerializeToNode(display)!.AsObject();
        metadata["unrealArabicDetection"] = JsonSerializer.SerializeToNode(detection);
        return metadata;
    }

    public XUnityExportResult ExportXUnityAutoTranslator(string destination, bool final = false, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        var allUnits = store.Query("""
            SELECT id,path,locator,source,target,context,status,warning,revision,imported FROM units
            WHERE active=1 AND target<>'' AND warning=''
            ORDER BY path,locator
            """, ProjectStore.ReadUnit);
        var displayFont = settings.ResolveDisplayFont();
        var unityDisplay = settings.ResolveUnityDisplayOptions();
        string engineName = settings.ScannedEngine;
        if (string.IsNullOrWhiteSpace(engineName)) engineName = "unity";
        return XUnityAutoTranslatorExporter.Export(destination, allUnits, displayFont, unityDisplay, final, engineName, cancellation);
    }
}
