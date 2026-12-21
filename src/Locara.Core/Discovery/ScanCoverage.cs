namespace Locara.Core;

public enum ScanCoverageMode { Quick, Deep }

public enum ScanCoverageReason
{
    Indexed, SavedScan, Extracted, ExplicitExclusion, EngineMetadata, OtherLocale, NoRecognizedKeys,
    Duplicate, Unsupported, Unreadable, UnknownFormat, NestedContainer, Encrypted, Budget,
    SavedSelection, SavedExclusion, NoSavedDecision
}

public sealed record ScanCoverageKey(string Locator, string? Table, string? Language, ScanCoverageReason Reason);

public sealed record ScanCoverageResource(
    string Path, string? Parent, string? Format, string? Language, ScanCoverageReason Reason,
    bool Inspected, IReadOnlyList<ScanCoverageKey> Keys, int UndisplayedKeys = 0);

public sealed record ScanCoveragePackage(string Path, string Format);

public sealed record ScanCoverageReport(
    string Package, string Scope, ScanCoverageMode Mode, IReadOnlyList<ScanCoverageResource> Resources,
    IReadOnlyList<ScanCoveragePackage> Packages,
    bool HasSavedScan, bool SavedKeysLimited, int UndisplayedResources,
    ScanCoverageReason? PackageIssue = null);

public sealed partial class ProjectService
{
    private const int CoverageResourceLimit = 12_000;
    private const int CoverageKeyLimit = 50_000;
    private const int CoveragePayloadLimit = 24 * 1024 * 1024;
    private const int CoverageByteBudget = 192 * 1024 * 1024;

    private sealed record SavedCoverageKey(string Path, string Locator, string Context, bool Selected, string? Source);

    /// <summary>
    /// Reads the selected source and compares recognized keys with the last saved scan for that source/package.
    /// No project rows are changed and protected resources are reported only through their normal reader.
    /// </summary>
    public ScanCoverageReport InspectScanCoverage(ScanCoverageMode mode, CancellationToken cancellation = default,
        string? scopePackage = null)
    {
        cancellation.ThrowIfCancellationRequested();
        string root = settings.Source;
        if (root.Length == 0) throw new InvalidOperationException("Choose a project source.");
        string package = Directory.Exists(root) ? PackageChoice(root) : "";
        if (package.Length == 0 && settings.SelectedPackageRaw.Length == 0 && settings.ScannedSource == root)
            package = settings.ScannedPackage;
        if (package == LooseFiles) package = "";
        else if (package.Length > 0) package = Identity.SafePath(package);
        bool directory = Directory.Exists(root);
        if (directory && scopePackage != null)
            package = scopePackage.Length == 0 ? "" : Identity.SafePath(scopePackage);
        bool pakOnly = directory && UnrealPakFormat.Instance.Supports(package);
        var input = new Source(root, pakOnly ? "" : package);
        string label = package.Length > 0 ? package : directory ? "" : Path.GetFileName(root);
        bool hasSaved = settings.ScannedSource == root && settings.ScannedPackage == input.Package;
        ScanCoveragePackage[] packages = [];
        var rows = new List<ScanCoverageResource>();
        int undisplayedResources = 0;
        int remainingKeys = CoverageKeyLimit;
        long remainingBytes = CoverageByteBudget;
        bool savedLimited = false;

        try
        {
            using var folder = directory ? new FolderContainer().Index(root, null, cancellation) : null;
            if (folder != null)
                packages = folder.Entries.Where(entry => Containers.IsArchive(entry.Path) || UnrealPakFormat.Instance.Supports(entry.Path))
                    .Select(entry => new ScanCoveragePackage(entry.Path, Path.GetExtension(entry.Path).ToLowerInvariant()))
                    .ToArray();
            if (pakOnly && !packages.Any(candidate => candidate.Path == package))
                throw new FileNotFoundException();
            using var selected = folder == null || input.Package.Length > 0 ? Open(input, null, cancellation) : null;
            var index = selected ?? folder!;
            var entries = pakOnly ? index.Entries.Where(entry => entry.Path == package).ToArray() : index.Entries;
            var formats = hasSaved
                ? store.Query("SELECT path, format FROM files WHERE active=1",
                    r => (Path: r.GetString(0), Format: r.GetString(1)))
                    .ToDictionary(r => r.Path, r => r.Format, StringComparer.Ordinal)
                : new Dictionary<string, string>(StringComparer.Ordinal);
            var savedRows = hasSaved
                ? store.Query("""
                    SELECT path, locator, context, active,
                        CASE WHEN $deep AND length(source)<=8192 THEN source ELSE NULL END
                    FROM units WHERE active IN (1, 2) AND ($path='' OR path=$path)
                    ORDER BY path, locator LIMIT $limit
                    """, r => new SavedCoverageKey(r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt32(3) == 1,
                        r.IsDBNull(4) ? null : r.GetString(4)), ("$limit", CoverageKeyLimit + 1),
                    ("$deep", mode == ScanCoverageMode.Deep), ("$path", pakOnly ? package : ""))
                : [];
            savedLimited = savedRows.Count > CoverageKeyLimit;
            var savedByPath = savedRows.Take(CoverageKeyLimit)
                .ToLookup(r => r.Path, StringComparer.Ordinal);
            var explicitSelection = settings.LoadFileSelection(package);
            var savedErrors = hasSaved ? settings.ReadScanErrors().ToLookup(d => d.Path, StringComparer.Ordinal) : null;
            var profile = mode == ScanCoverageMode.Deep
                ? Engines.Resolve(settings.Engine, index.Entries.Select(e => e.Path).ToList(), input.Path)
                : null;
            bool rpgDataAtRoot = profile?.Name == "rpgmaker" && Engines.RpgDataAtRoot(input.Path);
            bool catalog = input.IsArchive && StarTruckerCatalog.IsGameArchive(input.Path);
            bool templates = GameRuntime.HasArabicTemplates(input.Path);

            foreach (var entry in entries)
            {
                cancellation.ThrowIfCancellationRequested();
                if (rows.Count >= CoverageResourceLimit)
                {
                    undisplayedResources++;
                    continue;
                }

                string path = input.Key(entry.Path);
                string? language = LocaleClassifier.ExtractPathLocale(entry.Path);
                var format = catalog
                    ? StarTruckerCatalog.Instance.Supports(entry.Path) ? StarTruckerCatalog.Instance : null
                    : Formats.For(entry.Path)
                        ?? (!input.IsArchive && File.Exists(input.Path) ? Formats.For(input.Path.Replace('\\', '/')) : null);
                string? formatName = formats.GetValueOrDefault(path) ?? format?.Name;

                if (Engines.IsEngineInternalMetadata(entry.Path) || (templates && !GameRuntime.IsArabicTemplate(entry.Path)))
                    Add(entry.Path, null, null, language, ScanCoverageReason.EngineMetadata, false, []);
                else if (mode == ScanCoverageMode.Quick && savedErrors?[path].FirstOrDefault() is { } savedError)
                    Add(entry.Path, null, formatName, language,
                        AesCode(savedError) is DiagnosticCode.UnrealAesMissingKey or DiagnosticCode.UnrealAesInvalidKey
                            ? ScanCoverageReason.Encrypted : ScanCoverageReason.Unreadable, false, []);
                else if (mode == ScanCoverageMode.Quick && formats.ContainsKey(path))
                    AddSaved(entry.Path, formatName, language, savedByPath[path], explicitSelection.TryGetValue(path, out bool included) && !included);
                else if (format is UnrealPakFormat && mode == ScanCoverageMode.Deep && !input.IsArchive)
                    InspectPak(entry, path);
                else if (format == null)
                    Add(entry.Path, null, null, language, IsCoverageContainer(entry.Path)
                        ? ScanCoverageReason.NestedContainer : ScanCoverageReason.UnknownFormat, false, []);
                else if (mode == ScanCoverageMode.Quick)
                    Add(entry.Path, null, formatName, language, ScanCoverageReason.Indexed, false, []);
                else if (format is UnrealPakFormat or UnrealStringTableFormat or UnityI2Format && input.IsArchive)
                    Add(entry.Path, null, format.Name, language, ScanCoverageReason.Unsupported, false, []);
                else
                    InspectOrdinary(entry, path, format, language);
            }

            void AddSaved(string path, string? format, string? language, IEnumerable<SavedCoverageKey> history,
                bool excluded)
            {
                var reason = excluded ? ScanCoverageReason.ExplicitExclusion : ScanCoverageReason.SavedScan;
                if (format != "unreal-pak")
                {
                    Add(path, null, format, language, reason, false,
                        history.Select(row => AsKey(row, row.Locator, format, language)));
                    return;
                }

                Add(path, null, format, language, reason, false, []);
                var groups = history.Select(row =>
                {
                    if (UnrealPakFormat.TrySplitPakLocator(row.Locator, out string child, out string locator))
                        return (Child: child, Format: "unreal-locres", Locator: locator, Row: row);
                    if (UnrealPakFormat.TrySplitPakStringTableLocator(row.Locator, out child, out locator))
                        return (Child: child, Format: "unreal-stringtable", Locator: locator, Row: row);
                    return (Child: path, Format: "unreal-pak", Locator: row.Locator, Row: row);
                }).GroupBy(row => (row.Child, row.Format));
                foreach (var group in groups)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (rows.Count >= CoverageResourceLimit)
                    {
                        undisplayedResources++;
                        continue;
                    }
                    string? childLocale = LocaleClassifier.ExtractPathLocale(group.Key.Child);
                    Add(group.Key.Child, path, group.Key.Format, childLocale, reason, false,
                        group.Select(row => AsKey(row.Row, row.Locator, row.Format, childLocale)));
                }

                static ScanCoverageKey AsKey(SavedCoverageKey row, string locator, string? format, string? locale) =>
                    CoverageKey(format, locator, row.Context, locale,
                        format == StarTruckerCatalog.Instance.Name && locator.StartsWith("duplicate:", StringComparison.Ordinal)
                            ? ScanCoverageReason.Duplicate
                            : row.Selected ? ScanCoverageReason.SavedSelection : ScanCoverageReason.SavedExclusion);
            }

            void InspectOrdinary(ResourceEntry entry, string path, IFormatHandler format, string? language)
            {
                string diskPath = ResolveDiskPath(input.Path, entry.Path);
                try
                {
                    long size = entry.Size;
                    bool streaming = !input.IsArchive
                        && LocalizationProviderRegistry.TryGetByName(format.Name, out var hintedProvider)
                        && hintedProvider.Metadata.UsesStreamedFileAccess;
                    if (streaming)
                    {
                        Identity.RequireNoLinks(diskPath);
                        if (format is UnrealStringTableFormat)
                        {
                            string companion = Path.ChangeExtension(diskPath, ".uexp");
                            if (File.Exists(companion))
                            {
                                Identity.RequireNoLinks(companion);
                                size = checked(size + new FileInfo(companion).Length);
                            }
                        }
                    }
                    bool resolveLooseCatalog = format is SourceKeyValuesFormat or CreationStringTableFormat;
                    // Bound both detection and extraction where the real reader consults the disk.
                    if (!Reserve(size * (streaming || resolveLooseCatalog && !input.IsArchive ? 2 : 1)))
                    {
                        Add(entry.Path, null, format.Name, language, ScanCoverageReason.Budget, false, []);
                        return;
                    }

                    if (resolveLooseCatalog)
                    {
                        if (input.FormatFor(entry.Path) is not { } resolved)
                        {
                            Add(entry.Path, null, null, language, ScanCoverageReason.UnknownFormat, false, []);
                            return;
                        }
                        format = resolved;
                    }

                    IReadOnlyList<TextSlot> slots;
                    if (streaming)
                    {
                        // Unity I2 and TextAsset share inputs. The scanner resolves the matching reader.
                        if (format is UnityI2Format or UnityAssetsFormat) format = input.FormatFor(entry.Path) ?? format;
                        if (!LocalizationProviderRegistry.TryGetByName(format.Name, out var provider))
                            throw new NotSupportedException();
                        slots = provider.ExtractFromDisk(diskPath, cancellation: cancellation);
                    }
                    else
                    {
                        byte[] bytes = entry.Read(cancellation);
                        if (format is SpreadsheetFormat && !ReserveCoverageWorkbook(bytes))
                        {
                            Add(entry.Path, null, format.Name, language, ScanCoverageReason.Budget, false, []);
                            return;
                        }
                        language = format switch
                        {
                            GodotTranslationFormat => GodotTranslationFormat.ReadLocale(bytes) ?? language,
                            UnityBundleFormat => UnityBundleFormat.DetectStringTableLocale(bytes) ?? language,
                            _ => language
                        };
                        slots = Formats.Extract(profile!, entry.Path, bytes, format,
                            settings.GetExtractionRule(path), rpgDataAtRoot, _ => { });
                    }
                    AddParsed(entry.Path, null, path, format.Name, language, slots);
                }
                catch (Exception error) when (CoverageReadError(error))
                {
                    Add(entry.Path, null, format.Name, language, CoverageFailure(error), true, []);
                }
            }

            void InspectPak(ResourceEntry entry, string path)
            {
                string diskPath = ResolveDiskPath(input.Path, entry.Path);
                UnrealPakArchiveInfo pak;
                try
                {
                    Identity.RequireNoLinks(diskPath);
                    if (!UnrealPakCodec.IsUnrealPakFile(diskPath))
                    {
                        Add(entry.Path, null, null, null, ScanCoverageReason.UnknownFormat, true, []);
                        return;
                    }
                    // Index work has its own bounds in the codec. Count it toward the report budget.
                    if (!Reserve(Math.Min(entry.Size, CoveragePayloadLimit)))
                    {
                        Add(entry.Path, null, "unreal-pak", null, ScanCoverageReason.Budget, false, []);
                        return;
                    }
                    pak = UnrealPakCodec.ReadIndex(diskPath, cancellation);
                }
                catch (Exception error) when (CoverageReadError(error))
                {
                    Add(entry.Path, null, "unreal-pak", null, CoverageFailure(error), true, []);
                    return;
                }

                Add(entry.Path, null, "unreal-pak", null, ScanCoverageReason.Indexed, true, []);
                var primaryPaths = UnrealPakFormat.SelectPrimaryLocresEntries(pak.Entries)
                    .Select(item => item.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var byPath = pak.Entries.ToLookup(item => item.Path, StringComparer.OrdinalIgnoreCase);
                foreach (var item in pak.Entries)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (rows.Count >= CoverageResourceLimit)
                    {
                        undisplayedResources++;
                        continue;
                    }
                    bool locres = UnrealLocresFormat.Instance.Supports(item.Path);
                    bool stringTableCandidate = UnrealStringTableFormat.Instance.Supports(item.Path)
                        && !item.Path.StartsWith("Engine/", StringComparison.OrdinalIgnoreCase);
                    string? formatName = locres ? "unreal-locres" : stringTableCandidate ? "unreal-stringtable" : null;
                    string? language = LocaleClassifier.ExtractPathLocale(item.Path);
                    if (byPath[item.Path].Skip(1).Any())
                        Add(item.Path, entry.Path, formatName, language, ScanCoverageReason.Duplicate, false, []);
                    else if (item.IsEncrypted)
                        Add(item.Path, entry.Path, formatName, language, ScanCoverageReason.Encrypted, false, []);
                    else if (formatName == null)
                        Add(item.Path, entry.Path, null, language, ScanCoverageReason.UnknownFormat, false, []);
                    else
                        InspectPakEntry(item, locres, formatName, language);
                }

                void InspectPakEntry(UnrealPakEntryInfo item, bool locres, string formatName, string? language)
                {
                    try
                    {
                        var companions = locres ? [] : byPath[Path.ChangeExtension(item.Path, ".uexp")].Take(2).ToArray();
                        if (companions.Length > 1)
                        {
                            Add(item.Path, entry.Path, formatName, language, ScanCoverageReason.Duplicate, false, []);
                            return;
                        }
                        var companion = companions.SingleOrDefault();
                        if (companion?.IsEncrypted == true)
                        {
                            Add(item.Path, entry.Path, formatName, language, ScanCoverageReason.Encrypted, false, []);
                            return;
                        }
                        if (!Reserve(item.UncompressedSize) || (companion != null && !Reserve(companion.UncompressedSize)))
                        {
                            Add(item.Path, entry.Path, formatName, language, ScanCoverageReason.Budget, false, []);
                            return;
                        }
                        byte[] bytes = UnrealPakCodec.ReadEntryBytes(diskPath, item, pak.Version, pak.CompressionMethods, cancellation);
                        if (!locres && !UnrealStringTableFormat.IsStringTableHeader(bytes))
                        {
                            Add(item.Path, entry.Path, null, language, ScanCoverageReason.UnknownFormat, true, []);
                            return;
                        }
                        IReadOnlyList<TextSlot> slots = locres ? UnrealLocresFormat.Instance.Extract(bytes)
                            : UnrealStringTableFormat.ExtractPair(bytes, companion == null ? null
                                : UnrealPakCodec.ReadEntryBytes(diskPath, companion, pak.Version, pak.CompressionMethods, cancellation));
                        AddParsed(item.Path, entry.Path, path, formatName, language, slots,
                            locator => locres ? UnrealPakFormat.MakePakLocator(item.Path, locator)
                                : UnrealPakFormat.MakePakStringTableLocator(item.Path, locator),
                            locres && !primaryPaths.Contains(item.Path));
                    }
                    catch (Exception error) when (CoverageReadError(error))
                    {
                        Add(item.Path, entry.Path, formatName, language, CoverageFailure(error), true, []);
                    }
                }
            }

            void AddParsed(string displayPath, string? parent, string path, string format, string? language,
                IReadOnlyList<TextSlot> slots, Func<string, string>? savedLocator = null, bool otherLocale = false)
            {
                var history = savedByPath[path].ToLookup(s => s.Locator, StringComparer.Ordinal);
                var duplicate = slots.GroupBy(s => s.Locator, StringComparer.Ordinal)
                    .Where(g => g.Skip(1).Any()).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
                bool explicitlyExcluded = explicitSelection.TryGetValue(path, out bool included) && !included;
                ScanCoverageReason reason = duplicate.Count > 0 ? ScanCoverageReason.Duplicate
                    : explicitlyExcluded ? ScanCoverageReason.ExplicitExclusion
                    : otherLocale ? ScanCoverageReason.OtherLocale
                    : slots.Count > 0 ? ScanCoverageReason.Extracted : ScanCoverageReason.NoRecognizedKeys;
                Add(displayPath, parent, format, language, reason, true, slots.Select(slot =>
                {
                    var historyKey = history[savedLocator?.Invoke(slot.Locator) ?? slot.Locator].FirstOrDefault();
                    ScanCoverageReason keyReason = duplicate.Contains(slot.Locator)
                        || (format == StarTruckerCatalog.Instance.Name && slot.Locator.StartsWith("duplicate:", StringComparison.Ordinal))
                        ? ScanCoverageReason.Duplicate
                        : explicitlyExcluded ? ScanCoverageReason.ExplicitExclusion
                        : otherLocale ? ScanCoverageReason.OtherLocale
                        : historyKey?.Source != slot.Source ? ScanCoverageReason.NoSavedDecision
                        : historyKey!.Selected ? ScanCoverageReason.SavedSelection : ScanCoverageReason.SavedExclusion;
                    return CoverageKey(format, slot.Locator, slot.Context, language, keyReason);
                }));
            }
        }
        catch (Exception error) when (CoverageReadError(error))
        {
            return new(label, package, mode, rows, packages, hasSaved, savedLimited, undisplayedResources, CoverageFailure(error));
        }
        cancellation.ThrowIfCancellationRequested();
        return new(label, package, mode, rows, packages, hasSaved, savedLimited, undisplayedResources);

        bool Reserve(long size)
        {
            if (size < 0 || size > CoveragePayloadLimit || size > remainingBytes) return false;
            remainingBytes -= size;
            return true;
        }

        bool ReserveCoverageWorkbook(byte[] bytes)
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var workbook = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Read);
            if (workbook.Entries.Count > 10_000) return false;
            long expanded = workbook.Entries.Sum(item => item.Length);
            return Reserve(expanded);
        }

        void Add(string path, string? parent, string? format, string? language, ScanCoverageReason reason,
            bool inspected, IEnumerable<ScanCoverageKey> keys)
        {
            var visible = new List<ScanCoverageKey>();
            int omitted = 0;
            foreach (var key in keys)
            {
                cancellation.ThrowIfCancellationRequested();
                if (remainingKeys == 0)
                {
                    omitted++;
                    continue;
                }
                visible.Add(key);
                remainingKeys--;
            }
            rows.Add(new(path, parent, format, language, reason, inspected, visible, omitted));
        }
    }

    private static bool IsCoverageContainer(string path) => Path.GetExtension(path).ToLowerInvariant() is
        ".pak" or ".pck" or ".zip" or ".pack" or ".arc" or ".ucas" or ".utoc" or ".rpa";

    private static bool CoverageReadError(Exception error) => error is IOException or UnauthorizedAccessException
        or InvalidDataException or InvalidOperationException or NotSupportedException or FormatException or ArgumentException
        or System.Text.Json.JsonException or System.Xml.XmlException or YamlDotNet.Core.YamlException
        or ICSharpCode.SharpZipLib.Zip.ZipException or OverflowException;

    private static ScanCoverageReason CoverageFailure(Exception error) => UnrealPakCodec.GetDiagnosticCode(error) switch
    {
        DiagnosticCode.UnrealAesMissingKey or DiagnosticCode.UnrealAesInvalidKey => ScanCoverageReason.Encrypted,
        _ when error is NotSupportedException => ScanCoverageReason.Unsupported,
        _ when error is InvalidDataException && (error.Message.StartsWith("Duplicate resource path:", StringComparison.Ordinal)
            || error.Message.StartsWith("Duplicate table key:", StringComparison.Ordinal)
            || error.Message.StartsWith("Duplicate worksheet key:", StringComparison.Ordinal))
            => ScanCoverageReason.Duplicate,
        _ => ScanCoverageReason.Unreadable
    };

    private static ScanCoverageKey CoverageKey(string? format, string locator, string context, string? language,
        ScanCoverageReason reason)
    {
        const string locresPrefix = "locres:";
        string? table = null;
        if (locator.StartsWith(locresPrefix, StringComparison.Ordinal))
        {
            int separator = locator.IndexOf(':', locresPrefix.Length);
            if (separator > locresPrefix.Length
                && int.TryParse(locator.AsSpan(locresPrefix.Length, separator - locresPrefix.Length), out int length)
                && length > 0 && length < locator.Length - separator - 1)
                table = locator.Substring(separator + 1, length);
        }
        else if (format == "unity-bundle" && locator.StartsWith("st:", StringComparison.Ordinal))
        {
            table = context;
            int open = context.LastIndexOf('(');
            if (open >= 0 && context.EndsWith(')'))
            {
                language = context[(open + 1)..^1];
                table = context[..open].TrimEnd();
            }
        }
        else if (format == "xlsx") table = context;
        else if (format is "csv" or "tsv") table = format.ToUpperInvariant();
        else if (format == "gamemaker-datawin") table = "STRG";
        else if (format == "unity-i2") table = "I2 Localization";
        else if (format == "godot-translation")
        {
            int separator = context.IndexOf(" · ", StringComparison.Ordinal);
            if (separator > 0)
            {
                table = context[..separator];
                int open = table.LastIndexOf('(');
                if (open >= 0 && table.EndsWith(')'))
                {
                    language ??= table[(open + 1)..^1];
                    table = table[..open].TrimEnd();
                }
            }
        }
        return new(locator, table, language, reason);
    }
}
