namespace Locara.Core;

internal sealed record BuildDbSnapshot(
    string ProjectName,
    string SourceRoot,
    string Engine,
    string ScannedSource,
    string ScannedPackage,
    string ScannedEngine,
    string ExtractionRevision,
    string ScanVersion,
    string GettextPoTarget,
    string TargetLanguageSlot,
    bool GameMakerShapeArabic,
    bool IncludeClassicUnityRtlPlugin,
    byte[]? UnrealAesKey,
    ArabicFontChoice DisplayFont,
    UnityArabicDisplayOptions UnityDisplay,
    ScanErrorClassification ScanErrors,
    Dictionary<string, string> Scanned,
    Dictionary<string, string> ScannedFormats,
    HashSet<string> ActiveUnitFilePaths,
    ILookup<string, Unit> Units,
    int BlockedCount,
    Dictionary<string, ExtractionRule> ExtractionRules);

internal sealed record DeferredUntranslatedSlotFallback(
    ResourceEntry? ExistingTarget,
    string ActualTargetPath,
    string TargetBefore,
    string TargetAfter,
    ResourceEntry? SourceEntry,
    string? StagedFilePath);

internal sealed record BuildPlan(PackagePreview Preview, IEngineProfile Profile,
    Dictionary<string, string> ExpectedHashes, List<PackageChange> Changes, bool ArabicDisplay);

internal sealed record GettextPotDelivery(string PotPath, Dictionary<string, string> EffectiveReplacements, byte[] RewrittenPotBytes);
internal sealed record CompanionUexpDelivery(string UexpRelPath, string BeforeHash, byte[] NewBytes);

internal sealed class BuildPreparationState(
    int blockedCount,
    Action<ResourceEntry, byte[]>? stageChange,
    Func<ResourceEntry, string>? reserveStreamedRewrite,
    Action<ResourceEntry, string>? commitStreamedRewrite)
{
    public Action<ResourceEntry, byte[]>? StageChange { get; } = stageChange;
    public Func<ResourceEntry, string>? ReserveStreamedRewrite { get; } = reserveStreamedRewrite;
    public Action<ResourceEntry, string>? CommitStreamedRewrite { get; } = commitStreamedRewrite;

    public Dictionary<string, string> ExpectedHashes { get; } = new(StringComparer.Ordinal);
    public List<PackageChange> Changes { get; } = [];
    public List<PlannedResource> Resources { get; } = [];
    public List<UnityAddressablesCatalog.BundleUpdate> BundleUpdates { get; } = [];
    public Dictionary<string, List<(string SourcePakPath, Dictionary<string, string> Replacements)>> UnrealPatchGroups { get; }
        = new(StringComparer.OrdinalIgnoreCase);
    public List<GettextPotDelivery> GettextPotDeliveries { get; } = [];
    public List<CompanionUexpDelivery> CompanionUexpDeliveries { get; } = [];
    public List<DeferredUntranslatedSlotFallback> DeferredUntranslatedSlotFallbacks { get; } = [];
    public List<string> SkippedUnroutableFiles { get; } = [];
    private readonly HashSet<string> skippedUnroutableSeen = new(StringComparer.OrdinalIgnoreCase);

    public int Blocked { get; set; } = blockedCount;
    public string Notice { get; set; } = "";
    public bool ArabicDisplay { get; set; }
    public bool TargetSlotApplied { get; set; }
    public bool GettextPoDelivered { get; set; }
    public bool I2ArabicUpdated { get; set; }
    public bool AnyNonI2UnityArabic { get; set; }
    public bool UnityAssetsArabicUpdated { get; set; }
    public bool UnityTmpPatchedInResource { get; set; }
    public bool UnityTmpStandalonePatched { get; set; }
    public bool UnityLooseFontsPatched { get; set; }
    public bool UnityClassicRtlPluginBundled { get; set; }
    public bool UnrealIoStorePatched { get; set; }

    public void AppendNotice(string message) =>
        Notice = Notice.Length == 0 ? message : Notice + "\n" + message;

    public bool HasRecordedChange(string path) =>
        Changes.Any(c => c.Path.Equals(path, StringComparison.OrdinalIgnoreCase));

    public void RecordExpectedOriginal(string path, string beforeHash)
    {
        if (!HasRecordedChange(path))
            ExpectedHashes[path] = beforeHash;
    }

    public void RecordSkippedUnroutable(string relPath, string resourceKey)
    {
        Resources.RemoveAll(r => r.Path == resourceKey);
        if (skippedUnroutableSeen.Add(relPath))
            SkippedUnroutableFiles.Add(relPath);
    }
}

public sealed partial class ProjectService
{
    private static TargetLanguageSlotResolution ResolveTargetLanguageSlotFromSnapshot(
        Source source, ResourceIndex index, BuildDbSnapshot db, CancellationToken cancellation)
    {
        string savedSlot = db.TargetLanguageSlot;
        if (savedSlot.Length == 0)
            return ResolveTargetLanguageSlot([TargetLanguageSlot.DefaultOriginal], savedSlot);

        var allIndexPaths = index.Entries.Select(e => e.Path).ToList();
        var profile = Engines.Resolve(db.Engine, allIndexPaths, source.Path);

        var activeUnitPaths = db.ActiveUnitFilePaths;
        var activeFileKeys = db.Scanned.Keys
            .Where(p => activeUnitPaths.Count == 0 || activeUnitPaths.Contains(p))
            .ToHashSet(StringComparer.Ordinal);

        if (activeFileKeys.Count == 0)
            return ResolveTargetLanguageSlot(TargetLanguageSlotService.WithDefaultSlot(null), savedSlot);

        var activeEntries = new List<ResourceEntry>();
        var activeRelPaths = new List<string>();
        foreach (var entry in index.Entries)
        {
            if (activeFileKeys.Contains(source.Key(entry.Path)))
            {
                activeEntries.Add(entry);
                activeRelPaths.Add(entry.Path);
            }
        }

        if (activeRelPaths.Count == 0)
            return ResolveTargetLanguageSlot(TargetLanguageSlotService.WithDefaultSlot(null), savedSlot);

        var merged = new Dictionary<string, TargetLanguageSlot>(StringComparer.Ordinal);

        void MergeSlot(TargetLanguageSlot slot)
        {
            if (slot.IsDefault) return;
            string groupKey = LocaleClassifier.GetPrimaryLanguageSubtag(slot.LocaleCode);
            if (groupKey.Length == 0)
                groupKey = LocaleClassifier.NormalizeLocaleKey(slot.LocaleCode);
            if (groupKey.Length == 0) return;

            if (!merged.TryGetValue(groupKey, out var existing))
            {
                merged[groupKey] = slot;
                return;
            }

            int combinedMatched = Math.Max(existing.MatchedResourceCount, slot.MatchedResourceCount);
            int combinedTotal = Math.Max(existing.TotalActiveResourceCount, slot.TotalActiveResourceCount);
            bool preferNew = slot.MatchedResourceCount > existing.MatchedResourceCount
                || (slot.MatchedResourceCount == existing.MatchedResourceCount
                    && slot.DisplayLabel.Length > existing.DisplayLabel.Length);
            var chosen = preferNew ? slot : existing;
            merged[groupKey] = chosen with
            {
                MatchedResourceCount = combinedMatched,
                TotalActiveResourceCount = combinedTotal
            };
        }

        foreach (var slot in TargetLanguageSlotService.DiscoverFromPaths(activeRelPaths, allIndexPaths, profile.Name))
            MergeSlot(slot);

        if (!source.IsArchive)
        {
            int i2ActiveCount = 0;
            var i2Counts = new Dictionary<string, (string Code, int Count)>(StringComparer.Ordinal);
            int pakActiveCount = 0;
            var pakCounts = new Dictionary<string, (string Code, int Count)>(StringComparer.Ordinal);

            foreach (var entry in activeEntries)
            {
                cancellation.ThrowIfCancellationRequested();
                var format = source.FormatFor(entry.Path);
                if (format is UnityI2Format)
                {
                    i2ActiveCount++;
                    string fullPath = ResolveDiskPath(source.Path, entry.Path);
                    var seenInFile = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var col in UnityI2Format.ListAvailableLanguages(fullPath))
                    {
                        string rawCode = !string.IsNullOrWhiteSpace(col.Code) ? col.Code.Trim() : col.Name.Trim();
                        if (string.IsNullOrWhiteSpace(rawCode)
                            || LocaleClassifier.IsEnglishLocaleCode(rawCode)
                            || LocaleClassifier.IsEnglishLocaleCode(col.Name))
                            continue;

                        string normKey = LocaleClassifier.GetPrimaryLanguageSubtag(rawCode);
                        if (normKey.Length == 0) normKey = LocaleClassifier.NormalizeLocaleKey(rawCode);
                        if (normKey.Length == 0 || !seenInFile.Add(normKey)) continue;

                        if (i2Counts.TryGetValue(normKey, out var cur))
                            i2Counts[normKey] = (cur.Code, cur.Count + 1);
                        else
                            i2Counts[normKey] = (rawCode, 1);
                    }
                }
                else if (format is UnrealPakFormat)
                {
                    pakActiveCount++;
                    string fullPath = ResolveDiskPath(source.Path, entry.Path);
                    var seenInFile = new HashSet<string>(StringComparer.Ordinal);
                    foreach (string loc in UnrealPakFormat.ListAvailableLocresLocales(fullPath, source.UnrealAesKey))
                    {
                        if (string.IsNullOrWhiteSpace(loc) || LocaleClassifier.IsEnglishLocaleCode(loc))
                            continue;

                        string normKey = LocaleClassifier.GetPrimaryLanguageSubtag(loc);
                        if (normKey.Length == 0) normKey = LocaleClassifier.NormalizeLocaleKey(loc);
                        if (normKey.Length == 0 || !seenInFile.Add(normKey)) continue;

                        if (pakCounts.TryGetValue(normKey, out var cur))
                            pakCounts[normKey] = (cur.Code, cur.Count + 1);
                        else
                            pakCounts[normKey] = (loc, 1);
                    }
                }
            }

            foreach (var (_, (code, count)) in i2Counts)
            {
                MergeSlot(new TargetLanguageSlot(
                    code,
                    TargetLanguageSlotService.FormatSlotDisplayLabel(code),
                    LanguageSlotDeliveryKind.UnityI2Column,
                    count,
                    i2ActiveCount));
            }

            foreach (var (_, (code, count)) in pakCounts)
            {
                MergeSlot(new TargetLanguageSlot(
                    code,
                    TargetLanguageSlotService.FormatSlotDisplayLabel(code),
                    LanguageSlotDeliveryKind.UnrealLocres,
                    count,
                    pakActiveCount));
            }
        }

        var discovered = merged.Values.ToList();
        discovered.Sort((a, b) =>
        {
            int countCmp = b.MatchedResourceCount.CompareTo(a.MatchedResourceCount);
            return countCmp != 0
                ? countCmp
                : string.Compare(a.DisplayLabel, b.DisplayLabel, StringComparison.Ordinal);
        });
        return ResolveTargetLanguageSlot(TargetLanguageSlotService.WithDefaultSlot(discovered), savedSlot);
    }
}
