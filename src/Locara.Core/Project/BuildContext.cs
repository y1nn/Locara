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
    UnrealArabicDisplayOptions UnrealDisplay,
    ScanErrorClassification ScanErrors,
    Dictionary<string, string> Scanned,
    Dictionary<string, string> ScannedFormats,
    HashSet<string> ActiveUnitFilePaths,
    ILookup<string, Unit> Units,
    int BlockedCount,
    Dictionary<string, ExtractionRule> ExtractionRules)
{
    internal DisplayGroups Groups { get; init; } = new();
    internal DiagnosticSlots? Diagnostic { get; init; }
}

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

        var slots = DiscoverTargetLanguageSlots(
            source, index, db.Engine, db.Scanned.Keys, db.ActiveUnitFilePaths, cancellation);
        return ResolveTargetLanguageSlot(slots, savedSlot);
    }
}
