using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Locara.Core;

public enum LanguageSlotDeliveryKind
{
    OriginalSource,
    SiblingFiles,
    UnrealLocres,
    UnityI2Column,
    UnityAddressables,
    GodotTranslation
}

public sealed record TargetLanguageSlot(
    string LocaleCode,
    string DisplayLabel,
    LanguageSlotDeliveryKind Kind,
    int MatchedResourceCount,
    int TotalActiveResourceCount)
{
    public bool IsDefault => string.IsNullOrWhiteSpace(LocaleCode);

    public static TargetLanguageSlot DefaultOriginal { get; } = new(
        "",
        "استبدال اللغة الأصلية (الإنجليزية — افتراضي)",
        LanguageSlotDeliveryKind.OriginalSource,
        0,
        0);
}

/// <summary>
/// Pre-normalized reusable lookup index of resource paths and locale sibling candidates.
/// </summary>
public sealed class TargetSlotPathIndex
{
    internal sealed record IndexedLocalePath(
        int Order,
        string OriginalPath,
        string NormalizedPath,
        string Locale,
        string PrimarySubtag,
        string NormalizedLocaleKey,
        string BaseLanguageCode,
        bool IsEnglish,
        bool FastSkeletonRewrite,
        string? Skeleton,
        string? BundleSkeleton,
        bool IsPo,
        string ContainerAndDirectory);

    internal sealed record CachedSourcePathInfo(
        string OriginalPath,
        string NormalizedPath,
        string? ActiveLocale,
        bool FastSkeletonRewrite,
        string? Skeleton,
        string? BundleSkeleton,
        bool IsGettextTemplate,
        string ContainerAndDirectory,
        bool HasLocaleDirectory,
        string PrefixBeforeLocaleDir,
        string Extension,
        bool IsExplicitLocDir,
        string BareLocaleDirExtKey);

    public static TargetSlotPathIndex Empty { get; } = new(
        sourceCount: 0,
        exactPaths: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
        sourceInfoByPath: new Dictionary<string, CachedSourcePathInfo>(StringComparer.Ordinal),
        entriesByNormalizedPath: new Dictionary<string, List<IndexedLocalePath>>(StringComparer.OrdinalIgnoreCase),
        localeEntries: [],
        entriesByBaseLanguage: new Dictionary<string, List<IndexedLocalePath>>(StringComparer.Ordinal),
        distinctNonEnglishLocales: [],
        distinctLocalesByBaseCode: new Dictionary<string, List<string>>(StringComparer.Ordinal),
        bySkeleton: new Dictionary<string, List<IndexedLocalePath>>(StringComparer.OrdinalIgnoreCase),
        byBundleSkeleton: new Dictionary<string, List<IndexedLocalePath>>(StringComparer.OrdinalIgnoreCase),
        poByDirectory: new Dictionary<string, List<IndexedLocalePath>>(StringComparer.OrdinalIgnoreCase),
        bareLocaleStemByDirAndExt: new Dictionary<string, List<IndexedLocalePath>>(StringComparer.OrdinalIgnoreCase),
        directoryLocalesByPrefix: new Dictionary<string, List<(string DirLocale, string NormalizedKey)>>(StringComparer.OrdinalIgnoreCase));

    private readonly Dictionary<string, string> exactPaths;
    private readonly Dictionary<string, CachedSourcePathInfo> sourceInfoByPath;
    private readonly List<IndexedLocalePath> localeEntries;
    private readonly Dictionary<string, List<IndexedLocalePath>> entriesByBaseLanguage;
    private readonly Dictionary<string, List<(string DirLocale, string NormalizedKey)>> directoryLocalesByPrefix;
    private readonly ConcurrentDictionary<string, CachedSourcePathInfo> extraSourceInfoCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Dictionary<string, List<IndexedLocalePath>>> reversedNonEnglishCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(string BaseCode, string ActiveLocale), Dictionary<string, List<IndexedLocalePath>>> reversedByBaseCache = new();

    internal int SourceCount { get; }
    internal Dictionary<string, List<IndexedLocalePath>> EntriesByNormalizedPath { get; }
    internal string[] DistinctNonEnglishLocales { get; }
    internal Dictionary<string, List<string>> DistinctLocalesByBaseCode { get; }
    internal Dictionary<string, List<IndexedLocalePath>> BySkeleton { get; }
    internal Dictionary<string, List<IndexedLocalePath>> ByBundleSkeleton { get; }
    internal Dictionary<string, List<IndexedLocalePath>> PoByDirectory { get; }
    internal Dictionary<string, List<IndexedLocalePath>> BareLocaleStemByDirAndExt { get; }

    public int Count => exactPaths.Count;
    public IReadOnlyDictionary<string, string> ExactPaths => exactPaths;

    internal bool HasAnyPaths => exactPaths.Count > 0;
    internal bool HasLocalePaths => localeEntries.Count > 0;
    internal bool HasNonEnglishLocalePaths => DistinctNonEnglishLocales.Length > 0;

    internal TargetSlotPathIndex(
        int sourceCount,
        Dictionary<string, string> exactPaths,
        Dictionary<string, CachedSourcePathInfo> sourceInfoByPath,
        Dictionary<string, List<IndexedLocalePath>> entriesByNormalizedPath,
        List<IndexedLocalePath> localeEntries,
        Dictionary<string, List<IndexedLocalePath>> entriesByBaseLanguage,
        string[] distinctNonEnglishLocales,
        Dictionary<string, List<string>> distinctLocalesByBaseCode,
        Dictionary<string, List<IndexedLocalePath>> bySkeleton,
        Dictionary<string, List<IndexedLocalePath>> byBundleSkeleton,
        Dictionary<string, List<IndexedLocalePath>> poByDirectory,
        Dictionary<string, List<IndexedLocalePath>> bareLocaleStemByDirAndExt,
        Dictionary<string, List<(string DirLocale, string NormalizedKey)>> directoryLocalesByPrefix)
    {
        SourceCount = sourceCount;
        this.exactPaths = exactPaths;
        this.sourceInfoByPath = sourceInfoByPath;
        EntriesByNormalizedPath = entriesByNormalizedPath;
        this.localeEntries = localeEntries;
        this.entriesByBaseLanguage = entriesByBaseLanguage;
        DistinctNonEnglishLocales = distinctNonEnglishLocales;
        DistinctLocalesByBaseCode = distinctLocalesByBaseCode;
        BySkeleton = bySkeleton;
        ByBundleSkeleton = byBundleSkeleton;
        PoByDirectory = poByDirectory;
        BareLocaleStemByDirAndExt = bareLocaleStemByDirAndExt;
        this.directoryLocalesByPrefix = directoryLocalesByPrefix;
    }

    internal bool TryGetBareLocaleSiblings(CachedSourcePathInfo active, [NotNullWhen(true)] out List<IndexedLocalePath>? siblings)
    {
        siblings = null;
        if (!string.IsNullOrWhiteSpace(active.ActiveLocale)
            || active.Skeleton != null
            || active.BundleSkeleton != null
            || active.IsGettextTemplate
            || !active.IsExplicitLocDir
            || active.Extension.Length == 0)
        {
            return false;
        }
        if (!BareLocaleStemByDirAndExt.TryGetValue(active.BareLocaleDirExtKey, out var list) || list.Count < 2)
            return false;

        string? firstSubtag = null;
        foreach (var entry in list)
        {
            if (entry.IsEnglish || entry.PrimarySubtag.Length == 0) continue;
            if (firstSubtag == null) firstSubtag = entry.PrimarySubtag;
            else if (!string.Equals(firstSubtag, entry.PrimarySubtag, StringComparison.Ordinal))
            {
                siblings = list;
                return true;
            }
        }
        return false;
    }

    public bool TryGetExactPath(string path, [NotNullWhen(true)] out string? indexedPath)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            indexedPath = null;
            return false;
        }
        return exactPaths.TryGetValue(TargetLanguageSlotService.NormalizePath(path), out indexedPath);
    }

    internal bool TryGetExactNormalized(string normalizedPath, [NotNullWhen(true)] out string? indexedPath) =>
        exactPaths.TryGetValue(normalizedPath, out indexedPath);

    internal CachedSourcePathInfo GetOrCreateSourceInfo(string sourcePath)
    {
        if (sourceInfoByPath.TryGetValue(sourcePath, out var existing))
            return existing;
        return extraSourceInfoCache.GetOrAdd(sourcePath, TargetLanguageSlotService.BuildSourcePathInfo);
    }

    internal Dictionary<string, List<IndexedLocalePath>> GetReversedNonEnglishMap(string activeLocale) =>
        reversedNonEnglishCache.GetOrAdd(activeLocale, loc => BuildReversedMap(localeEntries, loc, nonEnglishOnly: true));

    internal Dictionary<string, List<IndexedLocalePath>> GetReversedMapForBaseLanguage(string baseLanguageCode, string activeLocale) =>
        reversedByBaseCache.GetOrAdd((baseLanguageCode, activeLocale), key =>
            entriesByBaseLanguage.TryGetValue(key.BaseCode, out var subset)
                ? BuildReversedMap(subset, key.ActiveLocale, nonEnglishOnly: false)
                : new Dictionary<string, List<IndexedLocalePath>>(StringComparer.OrdinalIgnoreCase));

    internal bool TryFindExistingSiblingDirectoryLocale(
        CachedSourcePathInfo sourceInfo,
        string targetLocaleCode,
        out string existingLocale)
    {
        existingLocale = "";
        if (directoryLocalesByPrefix.Count == 0
            || !sourceInfo.HasLocaleDirectory
            || !directoryLocalesByPrefix.TryGetValue(sourceInfo.PrefixBeforeLocaleDir, out var dirLocales))
        {
            return false;
        }

        string? best = null;
        string targetNormKey = LocaleClassifier.NormalizeLocaleKey(targetLocaleCode);
        int bestRank = int.MaxValue;

        foreach (var (dirLocale, dirNormKey) in dirLocales)
        {
            if (!LocaleClassifier.LocalesMatch(dirLocale, targetLocaleCode))
                continue;

            int rank = string.Equals(dirLocale, targetLocaleCode, StringComparison.OrdinalIgnoreCase)
                ? 0
                : string.Equals(dirNormKey, targetNormKey, StringComparison.Ordinal)
                    ? 1
                    : 2;

            if (rank < bestRank || (rank == bestRank && best != null && string.Compare(dirLocale, best, StringComparison.Ordinal) < 0))
            {
                bestRank = rank;
                best = dirLocale;
            }
        }

        if (best != null)
        {
            existingLocale = best;
            return true;
        }
        return false;
    }

    private static Dictionary<string, List<IndexedLocalePath>> BuildReversedMap(
        List<IndexedLocalePath> sourceEntries,
        string activeLocale,
        bool nonEnglishOnly)
    {
        var map = new Dictionary<string, List<IndexedLocalePath>>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in sourceEntries)
        {
            if (nonEnglishOnly && entry.IsEnglish)
                continue;
            if (!TargetLanguageSlotService.TryRewriteWithCachedSkeleton(
                entry.OriginalPath, entry.FastSkeletonRewrite, entry.Skeleton, activeLocale, out string reversed))
                continue;
            string normReversed = entry.FastSkeletonRewrite ? reversed : TargetLanguageSlotService.NormalizePath(reversed);
            if (!map.TryGetValue(normReversed, out var bucket))
            {
                bucket = [];
                map[normReversed] = bucket;
            }
            bucket.Add(entry);
        }
        return map;
    }
}

/// <summary>
/// Discovers available non-English target language slots from project resource paths and resolves
/// sibling target paths (exact, equivalent locale spelling, or synthesized drop-in) cleanly.
/// </summary>
public static class TargetLanguageSlotService
{
    private const string LocalePlaceholder = "__locara_locale_slot__";

    private sealed record CachedPathIndex(int Count, TargetSlotPathIndex Index);

    private static readonly ConditionalWeakTable<IReadOnlyCollection<string>, CachedPathIndex> PathIndexCache = new();

    public static string FormatSlotDisplayLabel(string localeCode) =>
        LocaleClassifier.GetArabicAndNativeDisplayName(localeCode);

    public static bool LocalesMatch(string? a, string? b) =>
        LocaleClassifier.LocalesMatch(a, b);

    public static IReadOnlyList<TargetLanguageSlot> WithDefaultSlot(IReadOnlyList<TargetLanguageSlot>? discovered)
    {
        if (discovered is null || discovered.Count == 0)
            return [TargetLanguageSlot.DefaultOriginal];

        var list = new List<TargetLanguageSlot>(discovered.Count + 1)
        {
            TargetLanguageSlot.DefaultOriginal
        };
        foreach (var slot in discovered)
        {
            if (!slot.IsDefault)
                list.Add(slot);
        }
        return list;
    }

    public static TargetSlotPathIndex BuildPathIndex(IEnumerable<string>? allPaths)
    {
        if (allPaths is null)
            return TargetSlotPathIndex.Empty;

        int capacityHint = allPaths is IReadOnlyCollection<string> col ? col.Count : 0;
        if (allPaths is IReadOnlyCollection<string> emptyCol && emptyCol.Count == 0)
            return TargetSlotPathIndex.Empty;

        var exactPaths = new Dictionary<string, string>(capacityHint, StringComparer.OrdinalIgnoreCase);
        var sourceInfoByPath = new Dictionary<string, TargetSlotPathIndex.CachedSourcePathInfo>(capacityHint, StringComparer.Ordinal);
        var entriesByNormalizedPath = new Dictionary<string, List<TargetSlotPathIndex.IndexedLocalePath>>(StringComparer.OrdinalIgnoreCase);
        var localeEntries = new List<TargetSlotPathIndex.IndexedLocalePath>();
        var entriesByBaseLanguage = new Dictionary<string, List<TargetSlotPathIndex.IndexedLocalePath>>(StringComparer.Ordinal);
        var distinctNonEnglishLocales = new List<string>();
        var seenNonEnglishLocales = new HashSet<string>(StringComparer.Ordinal);
        var distinctLocalesByBaseCode = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var seenLocalesByBaseCode = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var bySkeleton = new Dictionary<string, List<TargetSlotPathIndex.IndexedLocalePath>>(StringComparer.OrdinalIgnoreCase);
        var byBundleSkeleton = new Dictionary<string, List<TargetSlotPathIndex.IndexedLocalePath>>(StringComparer.OrdinalIgnoreCase);
        var poByDirectory = new Dictionary<string, List<TargetSlotPathIndex.IndexedLocalePath>>(StringComparer.OrdinalIgnoreCase);
        var bareLocaleStemByDirAndExt = new Dictionary<string, List<TargetSlotPathIndex.IndexedLocalePath>>(StringComparer.OrdinalIgnoreCase);
        var directoryLocalesByPrefix = new Dictionary<string, List<(string DirLocale, string NormalizedKey)>>(StringComparer.OrdinalIgnoreCase);
        var seenDirLocalesByPrefix = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

        int sourceCount = 0;
        int order = 0;

        foreach (string path in allPaths)
        {
            sourceCount++;
            if (string.IsNullOrWhiteSpace(path))
                continue;

            string norm = NormalizePath(path);
            exactPaths.TryAdd(norm, path);

            bool hasLocaleDir = TrySplitAtLocaleDirectory(path, out string prefixBeforeLocale, out string dirLocale);
            if (hasLocaleDir)
            {
                if (!seenDirLocalesByPrefix.TryGetValue(prefixBeforeLocale, out var seenDirs))
                {
                    seenDirs = new HashSet<string>(StringComparer.Ordinal);
                    seenDirLocalesByPrefix[prefixBeforeLocale] = seenDirs;
                }
                if (seenDirs.Add(dirLocale))
                {
                    if (!directoryLocalesByPrefix.TryGetValue(prefixBeforeLocale, out var dirList))
                    {
                        dirList = [];
                        directoryLocalesByPrefix[prefixBeforeLocale] = dirList;
                    }
                    dirList.Add((dirLocale, LocaleClassifier.NormalizeLocaleKey(dirLocale)));
                }
            }

            string? locale = LocaleClassifier.ExtractAnyPathLocale(path);
            bool fastSkeletonRewrite = !path.Contains('(') && !path.Contains(LocalePlaceholder, StringComparison.Ordinal);
            string? skeleton = locale != null ? BuildSiblingSkeleton(path) : null;
            string? bundleSkeleton = locale != null ? BuildBundleSkeleton(path) : null;
            string dirKey = GetContainerAndDirectory(path);
            bool isGettextPot = LocaleClassifier.IsGettextTemplate(path);
            string innerPath = LocaleClassifier.StripContainerPrefix(path);
            string ext = Path.GetExtension(innerPath);
            bool isExplicitLocDir = LocaleClassifier.IsExplicitLocalizationDirectory(path);
            string bareDirExtKey = dirKey + "\0" + ext;

            sourceInfoByPath.TryAdd(path, new TargetSlotPathIndex.CachedSourcePathInfo(
                path,
                norm,
                locale,
                fastSkeletonRewrite,
                skeleton,
                bundleSkeleton,
                isGettextPot,
                dirKey,
                hasLocaleDir,
                prefixBeforeLocale,
                ext,
                isExplicitLocDir,
                bareDirExtKey));

            if (string.IsNullOrWhiteSpace(locale))
                continue;

            bool isEnglish = LocaleClassifier.IsEnglishLocaleCode(locale);
            string primarySubtag = LocaleClassifier.GetPrimaryLanguageSubtag(locale);
            string normLocaleKey = LocaleClassifier.NormalizeLocaleKey(locale);
            string baseLangCode = LocaleClassifier.GetBaseLanguageCode(locale);
            bool isPo = ext.Equals(".po", StringComparison.OrdinalIgnoreCase);
            bool isBareLocaleStemInLocDir = !isEnglish
                && isExplicitLocDir
                && ext.Length > 0
                && LocaleClassifier.IsKnownLocaleToken(Path.GetFileNameWithoutExtension(innerPath));

            var entry = new TargetSlotPathIndex.IndexedLocalePath(
                order++,
                path,
                norm,
                locale,
                primarySubtag,
                normLocaleKey,
                baseLangCode,
                isEnglish,
                fastSkeletonRewrite,
                skeleton,
                bundleSkeleton,
                isPo,
                dirKey);

            localeEntries.Add(entry);
            AddToBucket(entriesByNormalizedPath, norm, entry);

            if (baseLangCode.Length > 0)
            {
                AddToBucket(entriesByBaseLanguage, baseLangCode, entry);
                if (!seenLocalesByBaseCode.TryGetValue(baseLangCode, out var seenForBase))
                {
                    seenForBase = new HashSet<string>(StringComparer.Ordinal);
                    seenLocalesByBaseCode[baseLangCode] = seenForBase;
                }
                if (seenForBase.Add(locale))
                    AddToBucket(distinctLocalesByBaseCode, baseLangCode, locale);
            }

            if (!isEnglish && seenNonEnglishLocales.Add(locale))
                distinctNonEnglishLocales.Add(locale);

            if (skeleton != null)
                AddToBucket(bySkeleton, skeleton, entry);

            if (bundleSkeleton != null)
                AddToBucket(byBundleSkeleton, bundleSkeleton, entry);

            if (isPo)
                AddToBucket(poByDirectory, dirKey, entry);

            if (isBareLocaleStemInLocDir)
                AddToBucket(bareLocaleStemByDirAndExt, bareDirExtKey, entry);
        }

        if (sourceCount == 0)
            return TargetSlotPathIndex.Empty;

        return new TargetSlotPathIndex(
            sourceCount,
            exactPaths,
            sourceInfoByPath,
            entriesByNormalizedPath,
            localeEntries,
            entriesByBaseLanguage,
            [.. distinctNonEnglishLocales],
            distinctLocalesByBaseCode,
            bySkeleton,
            byBundleSkeleton,
            poByDirectory,
            bareLocaleStemByDirAndExt,
            directoryLocalesByPrefix);
    }

    private static TargetSlotPathIndex GetOrBuildPathIndex(IReadOnlyCollection<string>? allIndexPaths)
    {
        if (allIndexPaths is null || allIndexPaths.Count == 0)
            return TargetSlotPathIndex.Empty;

        int currentCount = allIndexPaths.Count;
        if (PathIndexCache.TryGetValue(allIndexPaths, out var cached) && cached.Count == currentCount)
            return cached.Index;

        var built = BuildPathIndex(allIndexPaths);
        PathIndexCache.AddOrUpdate(allIndexPaths, new CachedPathIndex(built.SourceCount, built));
        return built;
    }

    [OverloadResolutionPriority(1)]
    public static IReadOnlyList<TargetLanguageSlot> DiscoverFromPaths(
        IReadOnlyList<string> activeSourcePaths,
        IReadOnlyList<string> allIndexPaths,
        string engine = "")
    {
        if (activeSourcePaths is null || activeSourcePaths.Count == 0 || allIndexPaths is null || allIndexPaths.Count == 0)
            return [];

        return DiscoverFromPaths(activeSourcePaths, GetOrBuildPathIndex(allIndexPaths), engine);
    }

    public static IReadOnlyList<TargetLanguageSlot> DiscoverFromPaths(
        IReadOnlyList<string> activeSourcePaths,
        TargetSlotPathIndex? index,
        string engine = "")
    {
        if (activeSourcePaths is null || activeSourcePaths.Count == 0 || index is null || !index.HasNonEnglishLocalePaths)
            return [];

        var activeMeta = new List<TargetSlotPathIndex.CachedSourcePathInfo>(activeSourcePaths.Count);
        var seenActive = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string p in activeSourcePaths)
        {
            if (string.IsNullOrWhiteSpace(p)) continue;
            var info = index.GetOrCreateSourceInfo(p);
            if (seenActive.Add(info.NormalizedPath))
                activeMeta.Add(info);
        }

        if (activeMeta.Count == 0)
            return [];

        var matchedPairs = new List<(int Order, int ActiveIndex, TargetSlotPathIndex.IndexedLocalePath Entry)>();
        for (int i = 0; i < activeMeta.Count; i++)
        {
            var active = activeMeta[i];

            // 1. Direct rewrite candidates across distinct non-English locales
            foreach (string candLocale in index.DistinctNonEnglishLocales)
            {
                if (!TryRewriteWithCachedSkeleton(
                    active.OriginalPath, active.FastSkeletonRewrite, active.Skeleton, candLocale, out string rewritten))
                    continue;
                string normRewritten = active.FastSkeletonRewrite ? rewritten : NormalizePath(rewritten);
                if (string.Equals(active.NormalizedPath, normRewritten, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!index.EntriesByNormalizedPath.TryGetValue(normRewritten, out var exactEntries))
                    continue;
                foreach (var entry in exactEntries)
                {
                    if (!entry.IsEnglish
                        && entry.PrimarySubtag.Length > 0
                        && string.Equals(entry.Locale, candLocale, StringComparison.Ordinal))
                    {
                        matchedPairs.Add((entry.Order, i, entry));
                    }
                }
            }

            // 2. Skeleton matches
            if (active.Skeleton != null && index.BySkeleton.TryGetValue(active.Skeleton, out var skelEntries))
            {
                foreach (var entry in skelEntries)
                {
                    if (!entry.IsEnglish
                        && entry.PrimarySubtag.Length > 0
                        && !string.Equals(active.NormalizedPath, entry.NormalizedPath, StringComparison.OrdinalIgnoreCase))
                    {
                        matchedPairs.Add((entry.Order, i, entry));
                    }
                }
            }

            // 3. Unity Addressables bundle skeleton matches
            if (active.BundleSkeleton != null && index.ByBundleSkeleton.TryGetValue(active.BundleSkeleton, out var bundleEntries))
            {
                foreach (var entry in bundleEntries)
                {
                    if (!entry.IsEnglish
                        && entry.PrimarySubtag.Length > 0
                        && !string.Equals(active.NormalizedPath, entry.NormalizedPath, StringComparison.OrdinalIgnoreCase))
                    {
                        matchedPairs.Add((entry.Order, i, entry));
                    }
                }
            }

            // 4. Gettext .pot template -> sibling .po in same directory
            if (active.IsGettextTemplate && index.PoByDirectory.TryGetValue(active.ContainerAndDirectory, out var poEntries))
            {
                foreach (var entry in poEntries)
                {
                    if (!entry.IsEnglish
                        && entry.PrimarySubtag.Length > 0
                        && !string.Equals(active.NormalizedPath, entry.NormalizedPath, StringComparison.OrdinalIgnoreCase))
                    {
                        matchedPairs.Add((entry.Order, i, entry));
                    }
                }
            }

            // 4b. Neutral template file in explicit localization dir (e.g. Languages/sample.txt) -> bare-locale-stem siblings of same extension
            if (index.TryGetBareLocaleSiblings(active, out var bareEntries))
            {
                foreach (var entry in bareEntries)
                {
                    if (!entry.IsEnglish
                        && entry.PrimarySubtag.Length > 0
                        && !string.Equals(active.NormalizedPath, entry.NormalizedPath, StringComparison.OrdinalIgnoreCase))
                    {
                        matchedPairs.Add((entry.Order, i, entry));
                    }
                }
            }

            // 5. Fallback: candidate rewritten to active's locale
            if (!string.IsNullOrWhiteSpace(active.ActiveLocale)
                && index.GetReversedNonEnglishMap(active.ActiveLocale).TryGetValue(active.NormalizedPath, out var revEntries))
            {
                foreach (var entry in revEntries)
                {
                    if (entry.PrimarySubtag.Length > 0
                        && !string.Equals(active.NormalizedPath, entry.NormalizedPath, StringComparison.OrdinalIgnoreCase))
                    {
                        matchedPairs.Add((entry.Order, i, entry));
                    }
                }
            }
        }

        if (matchedPairs.Count == 0)
            return [];

        matchedPairs.Sort(static (a, b) =>
        {
            int c = a.Order.CompareTo(b.Order);
            return c != 0 ? c : a.ActiveIndex.CompareTo(b.ActiveIndex);
        });

        var groups = new Dictionary<string, SlotAccumulator>(StringComparer.Ordinal);
        int prevOrder = -1;
        int prevActiveIdx = -1;
        foreach (var (order, activeIdx, entry) in matchedPairs)
        {
            if (order == prevOrder && activeIdx == prevActiveIdx)
                continue;
            prevOrder = order;
            prevActiveIdx = activeIdx;

            if (!groups.TryGetValue(entry.PrimarySubtag, out var acc))
            {
                acc = new SlotAccumulator();
                groups[entry.PrimarySubtag] = acc;
            }

            acc.RecordMatch(
                activeMeta[activeIdx].NormalizedPath,
                entry.Locale,
                ClassifyDeliveryKind(entry.OriginalPath, engine));
        }

        if (groups.Count == 0)
            return [];

        int totalActive = activeMeta.Count;
        var slots = new List<TargetLanguageSlot>(groups.Count);
        foreach (var (_, acc) in groups)
        {
            string chosenLocale = acc.SelectPreferredLocaleCode();
            string label = FormatSlotDisplayLabel(chosenLocale);
            var kind = acc.SelectDeliveryKind();
            slots.Add(new TargetLanguageSlot(chosenLocale, label, kind, acc.MatchedSources.Count, totalActive));
        }

        slots.Sort((a, b) =>
        {
            int countCmp = b.MatchedResourceCount.CompareTo(a.MatchedResourceCount);
            return countCmp != 0
                ? countCmp
                : string.Compare(a.DisplayLabel, b.DisplayLabel, StringComparison.Ordinal);
        });

        return slots;
    }

    [OverloadResolutionPriority(1)]
    public static string? ResolveSiblingTargetPath(
        string sourcePath,
        string targetLocaleCode,
        IReadOnlyCollection<string> allIndexPaths,
        out bool existsInIndex)
    {
        var index = GetOrBuildPathIndex(allIndexPaths);
        return ResolveSiblingTargetPath(sourcePath, targetLocaleCode, index, out existsInIndex);
    }

    public static string? ResolveSiblingTargetPath(
        string sourcePath,
        string targetLocale,
        TargetSlotPathIndex? index,
        out bool targetExists)
    {
        targetExists = false;
        if (string.IsNullOrWhiteSpace(sourcePath) || string.IsNullOrWhiteSpace(targetLocale))
            return null;

        string target = targetLocale.Trim();
        var active = index is not null
            ? index.GetOrCreateSourceInfo(sourcePath)
            : BuildSourcePathInfo(sourcePath);

        // 1. Exact candidate match via TryBuildSiblingLocalePath
        bool hasDirectCandidate = TryRewriteWithCachedSkeleton(
            active.OriginalPath, active.FastSkeletonRewrite, active.Skeleton, target, out string directCandidate);
        if (hasDirectCandidate && index is not null)
        {
            string normDirect = active.FastSkeletonRewrite ? directCandidate : NormalizePath(directCandidate);
            if (index.TryGetExactNormalized(normDirect, out string? exactMatch))
            {
                targetExists = true;
                return exactMatch;
            }
        }

        // 2. Equivalent locale spelling match in index (e.g. "de" <-> "de-DE", "de_DE", or hashed Addressables bundle)
        if (index is not null && index.HasAnyPaths)
        {
            bool hasBareLocaleSiblings = index.TryGetBareLocaleSiblings(active, out var bareEntries);
            bool canMatchSiblings = active.Skeleton != null
                || active.BundleSkeleton != null
                || active.IsGettextTemplate
                || hasBareLocaleSiblings
                || !string.IsNullOrWhiteSpace(active.ActiveLocale);

            string targetBaseCode = canMatchSiblings ? LocaleClassifier.GetBaseLanguageCode(target) : "";
            if (canMatchSiblings
                && index.HasLocalePaths
                && targetBaseCode.Length > 0
                && index.DistinctLocalesByBaseCode.TryGetValue(targetBaseCode, out var candidateLocales))
            {
                string targetNormKey = LocaleClassifier.NormalizeLocaleKey(target);
                string? bestMatch = null;
                int bestRank = int.MaxValue;

                void Consider(TargetSlotPathIndex.IndexedLocalePath entry)
                {
                    if (string.Equals(active.NormalizedPath, entry.NormalizedPath, StringComparison.OrdinalIgnoreCase))
                        return;
                    if (!LocaleClassifier.LocalesMatch(entry.Locale, target))
                        return;

                    int rank = string.Equals(entry.Locale, target, StringComparison.OrdinalIgnoreCase)
                        ? 0
                        : string.Equals(entry.NormalizedLocaleKey, targetNormKey, StringComparison.Ordinal)
                            ? 1
                            : 2;

                    if (rank < bestRank
                        || (rank == bestRank && bestMatch != null && string.Compare(entry.OriginalPath, bestMatch, StringComparison.Ordinal) < 0))
                    {
                        bestRank = rank;
                        bestMatch = entry.OriginalPath;
                    }
                }

                // 2a. Direct rewrite for matching candidate locale tokens
                foreach (string candLocale in candidateLocales)
                {
                    if (!LocaleClassifier.LocalesMatch(candLocale, target))
                        continue;
                    if (!TryRewriteWithCachedSkeleton(
                        active.OriginalPath, active.FastSkeletonRewrite, active.Skeleton, candLocale, out string rewritten))
                        continue;
                    string normRewritten = active.FastSkeletonRewrite ? rewritten : NormalizePath(rewritten);
                    if (!index.EntriesByNormalizedPath.TryGetValue(normRewritten, out var exactEntries))
                        continue;
                    foreach (var entry in exactEntries)
                    {
                        if (string.Equals(entry.Locale, candLocale, StringComparison.Ordinal))
                            Consider(entry);
                    }
                }

                // 2b. Skeleton match
                if (active.Skeleton != null && index.BySkeleton.TryGetValue(active.Skeleton, out var skelEntries))
                {
                    foreach (var entry in skelEntries)
                        Consider(entry);
                }

                // 2c. Unity Addressables bundle skeleton match
                if (active.BundleSkeleton != null && index.ByBundleSkeleton.TryGetValue(active.BundleSkeleton, out var bundleEntries))
                {
                    foreach (var entry in bundleEntries)
                        Consider(entry);
                }

                // 2d. Gettext .pot -> sibling .po in same directory
                if (active.IsGettextTemplate && index.PoByDirectory.TryGetValue(active.ContainerAndDirectory, out var poEntries))
                {
                    foreach (var entry in poEntries)
                        Consider(entry);
                }

                // 2d-b. Neutral template file -> bare-locale-stem siblings of same extension in same explicit localization directory
                if (hasBareLocaleSiblings && bareEntries != null)
                {
                    foreach (var entry in bareEntries)
                        Consider(entry);
                }

                // 2e. Fallback: candidate rewritten to active's locale
                if (!string.IsNullOrWhiteSpace(active.ActiveLocale)
                    && index.GetReversedMapForBaseLanguage(targetBaseCode, active.ActiveLocale).TryGetValue(active.NormalizedPath, out var revEntries))
                {
                    foreach (var entry in revEntries)
                        Consider(entry);
                }

                if (bestMatch != null)
                {
                    targetExists = true;
                    return bestMatch;
                }
            }

            // 3. Partial sibling folder: adopt existing sibling directory's exact locale spelling when synthesizing drop-in path
            if (hasDirectCandidate
                && index.TryFindExistingSiblingDirectoryLocale(active, target, out string existingDirLocale)
                && TryRewriteWithCachedSkeleton(
                    active.OriginalPath, active.FastSkeletonRewrite, active.Skeleton, existingDirLocale, out string adoptedCandidate))
            {
                return adoptedCandidate;
            }
        }

        // 4. Fallback synthesized sibling path (for creating missing drop-in files)
        return hasDirectCandidate ? directCandidate : null;
    }

    internal static TargetSlotPathIndex.CachedSourcePathInfo BuildSourcePathInfo(string src)
    {
        bool hasLocaleDir = TrySplitAtLocaleDirectory(src, out string prefixBeforeLocale, out _);
        string dirKey = GetContainerAndDirectory(src);
        string inner = LocaleClassifier.StripContainerPrefix(src);
        string ext = Path.GetExtension(inner);
        return new TargetSlotPathIndex.CachedSourcePathInfo(
            src,
            NormalizePath(src),
            LocaleClassifier.ExtractAnyPathLocale(src),
            !src.Contains('(') && !src.Contains(LocalePlaceholder, StringComparison.Ordinal),
            BuildSiblingSkeleton(src),
            BuildBundleSkeleton(src),
            LocaleClassifier.IsGettextTemplate(src),
            dirKey,
            hasLocaleDir,
            prefixBeforeLocale,
            ext,
            LocaleClassifier.IsExplicitLocalizationDirectory(src),
            dirKey + "\0" + ext);
    }

    internal static bool TryRewriteWithCachedSkeleton(
        string originalPath,
        bool fastSkeletonRewrite,
        string? skeleton,
        string targetLocale,
        out string rewritten)
    {
        if (fastSkeletonRewrite)
        {
            if (skeleton == null)
            {
                rewritten = "";
                return false;
            }
            rewritten = skeleton.Replace(LocalePlaceholder, targetLocale, StringComparison.Ordinal);
            return true;
        }
        return LocaleClassifier.TryBuildSiblingLocalePath(originalPath, targetLocale, out rewritten);
    }

    private static void AddToBucket<TKey, TItem>(Dictionary<TKey, List<TItem>> map, TKey key, TItem item)
        where TKey : notnull
    {
        if (!map.TryGetValue(key, out var list))
        {
            list = [];
            map[key] = list;
        }
        list.Add(item);
    }

    internal static bool TrySplitAtLocaleDirectory(string resourcePath, out string prefixBeforeLocale, out string dirLocale)
    {
        prefixBeforeLocale = "";
        dirLocale = "";

        int bar = resourcePath.LastIndexOf(" | ", StringComparison.Ordinal);
        string containerPrefix = bar >= 0 ? resourcePath[..(bar + 3)] : "";
        string inner = (bar >= 0 ? resourcePath[(bar + 3)..] : resourcePath).Replace('\\', '/');

        int lastSlash = inner.LastIndexOf('/');
        if (lastSlash <= 0) return false;

        int segStart = 0;
        while (segStart < lastSlash)
        {
            int nextSlash = inner.IndexOf('/', segStart);
            if (nextSlash < 0 || nextSlash > lastSlash) break;
            int segLen = nextSlash - segStart;
            if (segLen > 0)
            {
                string seg = inner.Substring(segStart, segLen);
                if (LocaleClassifier.IsKnownLocaleToken(seg))
                {
                    prefixBeforeLocale = containerPrefix + inner[..segStart];
                    dirLocale = seg;
                    return true;
                }
            }
            segStart = nextSlash + 1;
        }

        return false;
    }

    private static string? BuildSiblingSkeleton(string resourcePath)
    {
        if (!LocaleClassifier.TryBuildSiblingLocalePath(resourcePath, LocalePlaceholder, out string rewritten))
            return null;
        return NormalizePath(rewritten);
    }

    private static string? BuildBundleSkeleton(string resourcePath)
    {
        string inner = LocaleClassifier.StripContainerPrefix(resourcePath);
        if (!inner.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase))
            return null;

        string? parenLocale = LocaleClassifier.ExtractParenthesizedLocale(resourcePath);
        if (string.IsNullOrWhiteSpace(parenLocale))
            return null;

        int bar = resourcePath.LastIndexOf(" | ", StringComparison.Ordinal);
        string containerPrefix = bar >= 0 ? resourcePath[..(bar + 3)] : "";
        int lastSlash = inner.LastIndexOf('/');
        string dirPrefix = lastSlash >= 0 ? inner[..(lastSlash + 1)] : "";
        string fileNoExt = Path.GetFileNameWithoutExtension(inner);

        int open = fileNoExt.LastIndexOf('(');
        int close = fileNoExt.LastIndexOf(')');
        if (open < 0 || close <= open)
            return null;

        // Strip trailing parenthesized locale + any immediately preceding language qualifier (including e.g. "chinese(simplified)")
        int cutStart = open;
        if (cutStart > 0 && fileNoExt[cutStart - 1] == ')')
        {
            int prevOpen = fileNoExt.LastIndexOf('(', cutStart - 1);
            if (prevOpen >= 0)
                cutStart = prevOpen;
        }
        while (cutStart > 0 && char.IsLetter(fileNoExt[cutStart - 1]))
            cutStart--;

        string before = fileNoExt[..cutStart];
        string after = fileNoExt[(close + 1)..];

        // Strip optional trailing Addressables hex hash suffix (e.g. "_8f3a12bc" or "_0123456789abcdef0123456789abcdef")
        int lastUnderscore = after.LastIndexOf('_');
        if (lastUnderscore >= 0)
        {
            string maybeHash = after[(lastUnderscore + 1)..];
            if (maybeHash.Length is >= 6 and <= 64 && IsHexString(maybeHash))
                after = after[..lastUnderscore];
        }

        return containerPrefix + dirPrefix + before + LocalePlaceholder + after + ".bundle";
    }

    private static bool IsHexString(string value)
    {
        foreach (char c in value)
        {
            bool isHex = (c is >= '0' and <= '9')
                || (c is >= 'a' and <= 'f')
                || (c is >= 'A' and <= 'F');
            if (!isHex) return false;
        }
        return value.Length > 0;
    }

    private static string GetContainerAndDirectory(string resourcePath)
    {
        int bar = resourcePath.LastIndexOf(" | ", StringComparison.Ordinal);
        string containerPrefix = bar >= 0 ? resourcePath[..(bar + 3)] : "";
        string inner = (bar >= 0 ? resourcePath[(bar + 3)..] : resourcePath).Replace('\\', '/');
        int lastSlash = inner.LastIndexOf('/');
        return containerPrefix + (lastSlash >= 0 ? inner[..lastSlash] : "");
    }

    internal static string NormalizePath(string resourcePath)
    {
        int bar = resourcePath.LastIndexOf(" | ", StringComparison.Ordinal);
        if (bar >= 0)
            return resourcePath[..(bar + 3)] + resourcePath[(bar + 3)..].Replace('\\', '/');
        return resourcePath.Replace('\\', '/');
    }

    private static LanguageSlotDeliveryKind ClassifyDeliveryKind(string resourcePath, string engine)
    {
        string ext = Path.GetExtension(LocaleClassifier.StripContainerPrefix(resourcePath));
        if (ext.Equals(".locres", StringComparison.OrdinalIgnoreCase))
            return LanguageSlotDeliveryKind.UnrealLocres;
        if (ext.Equals(".translation", StringComparison.OrdinalIgnoreCase))
            return LanguageSlotDeliveryKind.GodotTranslation;
        if (ext.Equals(".bundle", StringComparison.OrdinalIgnoreCase))
            return LanguageSlotDeliveryKind.UnityAddressables;

        if (!string.IsNullOrWhiteSpace(engine)
            && engine.Equals("unreal", StringComparison.OrdinalIgnoreCase)
            && ext.Equals(".locmeta", StringComparison.OrdinalIgnoreCase))
        {
            return LanguageSlotDeliveryKind.UnrealLocres;
        }

        return LanguageSlotDeliveryKind.SiblingFiles;
    }

    private sealed class SlotAccumulator
    {
        private readonly Dictionary<string, int> localeCounts = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<LanguageSlotDeliveryKind, int> kindCounts = [];

        public HashSet<string> MatchedSources { get; } = new(StringComparer.OrdinalIgnoreCase);

        public void RecordMatch(string normalizedSourcePath, string rawLocale, LanguageSlotDeliveryKind kind)
        {
            if (MatchedSources.Add(normalizedSourcePath))
            {
                localeCounts[rawLocale] = localeCounts.TryGetValue(rawLocale, out int c) ? c + 1 : 1;
                kindCounts[kind] = kindCounts.TryGetValue(kind, out int k) ? k + 1 : 1;
            }
        }

        public string SelectPreferredLocaleCode()
        {
            string best = "";
            int bestCount = -1;
            foreach (var (code, count) in localeCounts)
            {
                if (count > bestCount
                    || (count == bestCount && IsMoreSpecificCode(code, best)))
                {
                    bestCount = count;
                    best = code;
                }
            }
            return best;
        }

        public LanguageSlotDeliveryKind SelectDeliveryKind()
        {
            var bestKind = LanguageSlotDeliveryKind.SiblingFiles;
            int bestCount = -1;
            foreach (var (kind, count) in kindCounts)
            {
                if (count > bestCount || (count == bestCount && kind > bestKind))
                {
                    bestCount = count;
                    bestKind = kind;
                }
            }
            return bestKind;
        }

        private static bool IsMoreSpecificCode(string candidate, string current)
        {
            if (current.Length == 0) return true;
            bool candHasSep = LocaleClassifier.IsLocaleSubtagPair(candidate);
            bool currHasSep = LocaleClassifier.IsLocaleSubtagPair(current);
            if (candHasSep != currHasSep) return candHasSep;
            return string.Compare(candidate, current, StringComparison.Ordinal) < 0;
        }
    }
}
