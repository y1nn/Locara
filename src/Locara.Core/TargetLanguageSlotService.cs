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
/// Discovers available non-English target language slots from project resource paths and resolves
/// sibling target paths (exact, equivalent locale spelling, or synthesized drop-in) cleanly.
/// </summary>
public static class TargetLanguageSlotService
{
    private const string LocalePlaceholder = "__locara_locale_slot__";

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

    public static IReadOnlyList<TargetLanguageSlot> DiscoverFromPaths(
        IReadOnlyList<string> activeSourcePaths,
        IReadOnlyList<string> allIndexPaths,
        string engine = "")
    {
        if (activeSourcePaths is null || activeSourcePaths.Count == 0 || allIndexPaths is null || allIndexPaths.Count == 0)
            return [];

        var distinctActive = new List<string>(activeSourcePaths.Count);
        var seenActive = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string p in activeSourcePaths)
        {
            if (string.IsNullOrWhiteSpace(p)) continue;
            string norm = NormalizePath(p);
            if (seenActive.Add(norm))
                distinctActive.Add(p);
        }

        if (distinctActive.Count == 0)
            return [];

        var activeMeta = new List<ActivePathInfo>(distinctActive.Count);
        foreach (string src in distinctActive)
        {
            activeMeta.Add(new ActivePathInfo(
                src,
                NormalizePath(src),
                BuildSiblingSkeleton(src),
                BuildBundleSkeleton(src),
                LocaleClassifier.IsGettextTemplate(src),
                GetContainerAndDirectory(src)));
        }

        var groups = new Dictionary<string, SlotAccumulator>(StringComparer.Ordinal);
        foreach (string indexPath in allIndexPaths)
        {
            if (string.IsNullOrWhiteSpace(indexPath)) continue;
            string? locale = LocaleClassifier.ExtractAnyPathLocale(indexPath);
            if (string.IsNullOrWhiteSpace(locale) || LocaleClassifier.IsEnglishLocaleCode(locale))
                continue;

            string primaryKey = LocaleClassifier.GetPrimaryLanguageSubtag(locale);
            if (primaryKey.Length == 0) continue;

            string indexNorm = NormalizePath(indexPath);
            string? indexSkeleton = BuildSiblingSkeleton(indexPath);
            string? indexBundleSkeleton = BuildBundleSkeleton(indexPath);
            bool indexIsPo = Path.GetExtension(LocaleClassifier.StripContainerPrefix(indexPath))
                .Equals(".po", StringComparison.OrdinalIgnoreCase);
            string indexDirKey = GetContainerAndDirectory(indexPath);

            foreach (var active in activeMeta)
            {
                if (!IsSiblingMatch(active, indexPath, indexNorm, locale, indexSkeleton, indexBundleSkeleton, indexIsPo, indexDirKey))
                    continue;

                if (!groups.TryGetValue(primaryKey, out var acc))
                {
                    acc = new SlotAccumulator();
                    groups[primaryKey] = acc;
                }

                acc.RecordMatch(active.NormalizedPath, locale, ClassifyDeliveryKind(indexPath, engine));
            }
        }

        if (groups.Count == 0)
            return [];

        int totalActive = distinctActive.Count;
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

    public static string? ResolveSiblingTargetPath(
        string sourcePath,
        string targetLocaleCode,
        IReadOnlyCollection<string> allIndexPaths,
        out bool existsInIndex)
    {
        existsInIndex = false;
        if (string.IsNullOrWhiteSpace(sourcePath) || string.IsNullOrWhiteSpace(targetLocaleCode))
            return null;

        string target = targetLocaleCode.Trim();
        var indexLookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (allIndexPaths is not null)
        {
            foreach (string path in allIndexPaths)
            {
                if (string.IsNullOrWhiteSpace(path)) continue;
                string norm = NormalizePath(path);
                indexLookup.TryAdd(norm, path);
            }
        }

        // 1. Exact candidate match via TryBuildSiblingLocalePath
        bool hasDirectCandidate = LocaleClassifier.TryBuildSiblingLocalePath(sourcePath, target, out string directCandidate);
        if (hasDirectCandidate && indexLookup.TryGetValue(NormalizePath(directCandidate), out string? exactMatch))
        {
            existsInIndex = true;
            return exactMatch;
        }

        // 2. Equivalent locale spelling match in allIndexPaths (e.g. "de" <-> "de-DE", "de_DE", or hashed Addressables bundle)
        if (allIndexPaths is not null && allIndexPaths.Count > 0)
        {
            var active = new ActivePathInfo(
                sourcePath,
                NormalizePath(sourcePath),
                BuildSiblingSkeleton(sourcePath),
                BuildBundleSkeleton(sourcePath),
                LocaleClassifier.IsGettextTemplate(sourcePath),
                GetContainerAndDirectory(sourcePath));

            string targetNormKey = LocaleClassifier.NormalizeLocaleKey(target);
            string? bestMatch = null;
            int bestRank = int.MaxValue;

            foreach (string indexPath in allIndexPaths)
            {
                if (string.IsNullOrWhiteSpace(indexPath)) continue;
                string? candidateLocale = LocaleClassifier.ExtractAnyPathLocale(indexPath);
                if (string.IsNullOrWhiteSpace(candidateLocale) || !LocaleClassifier.LocalesMatch(candidateLocale, target))
                    continue;

                string indexNorm = NormalizePath(indexPath);
                string? indexSkeleton = BuildSiblingSkeleton(indexPath);
                string? indexBundleSkeleton = BuildBundleSkeleton(indexPath);
                bool indexIsPo = Path.GetExtension(LocaleClassifier.StripContainerPrefix(indexPath))
                    .Equals(".po", StringComparison.OrdinalIgnoreCase);
                string indexDirKey = GetContainerAndDirectory(indexPath);

                if (!IsSiblingMatch(active, indexPath, indexNorm, candidateLocale, indexSkeleton, indexBundleSkeleton, indexIsPo, indexDirKey))
                    continue;

                int rank = string.Equals(candidateLocale, target, StringComparison.OrdinalIgnoreCase)
                    ? 0
                    : string.Equals(LocaleClassifier.NormalizeLocaleKey(candidateLocale), targetNormKey, StringComparison.Ordinal)
                        ? 1
                        : 2;

                if (rank < bestRank
                    || (rank == bestRank && bestMatch != null && string.Compare(indexPath, bestMatch, StringComparison.Ordinal) < 0))
                {
                    bestRank = rank;
                    bestMatch = indexPath;
                }
            }

            if (bestMatch != null)
            {
                existsInIndex = true;
                return bestMatch;
            }

            // 3. Partial sibling folder: adopt existing sibling directory's exact locale spelling when synthesizing drop-in path
            if (hasDirectCandidate
                && TryFindExistingSiblingDirectoryLocale(sourcePath, target, allIndexPaths, out string existingDirLocale)
                && LocaleClassifier.TryBuildSiblingLocalePath(sourcePath, existingDirLocale, out string adoptedCandidate))
            {
                return adoptedCandidate;
            }
        }

        // 4. Fallback synthesized sibling path (for creating missing drop-in files)
        return hasDirectCandidate ? directCandidate : null;
    }

    private static bool IsSiblingMatch(
        ActivePathInfo active,
        string indexPath,
        string indexNorm,
        string indexLocale,
        string? indexSkeleton,
        string? indexBundleSkeleton,
        bool indexIsPo,
        string indexDirKey)
    {
        if (string.Equals(active.NormalizedPath, indexNorm, StringComparison.OrdinalIgnoreCase))
            return false;

        // Direct rewrite match
        if (LocaleClassifier.TryBuildSiblingLocalePath(active.OriginalPath, indexLocale, out string rewritten)
            && string.Equals(NormalizePath(rewritten), indexNorm, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Skeleton match (handles directory+filename locale combos and region/base differences like de-DE vs de)
        if (active.Skeleton != null && indexSkeleton != null
            && string.Equals(active.Skeleton, indexSkeleton, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Unity Addressables bundle structural match (handles different English language word spelling / hash suffixes)
        if (active.BundleSkeleton != null && indexBundleSkeleton != null
            && string.Equals(active.BundleSkeleton, indexBundleSkeleton, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Gettext .pot template -> sibling .po file in the same directory
        if (active.IsGettextTemplate && indexIsPo
            && string.Equals(active.ContainerAndDirectory, indexDirKey, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Fallback: rewrite candidate path to active's locale
        string? activeLocale = LocaleClassifier.ExtractAnyPathLocale(active.OriginalPath);
        if (!string.IsNullOrWhiteSpace(activeLocale)
            && LocaleClassifier.TryBuildSiblingLocalePath(indexPath, activeLocale, out string reversed)
            && string.Equals(NormalizePath(reversed), active.NormalizedPath, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static bool TryFindExistingSiblingDirectoryLocale(
        string sourcePath,
        string targetLocaleCode,
        IReadOnlyCollection<string> allIndexPaths,
        out string existingLocale)
    {
        existingLocale = "";
        if (!TrySplitAtLocaleDirectory(sourcePath, out string sourcePrefixBeforeLocale, out _))
            return false;

        string? best = null;
        string targetNormKey = LocaleClassifier.NormalizeLocaleKey(targetLocaleCode);
        int bestRank = int.MaxValue;

        foreach (string path in allIndexPaths)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            if (!TrySplitAtLocaleDirectory(path, out string candidatePrefixBeforeLocale, out string dirLocale))
                continue;
            if (!string.Equals(sourcePrefixBeforeLocale, candidatePrefixBeforeLocale, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!LocaleClassifier.LocalesMatch(dirLocale, targetLocaleCode))
                continue;

            int rank = string.Equals(dirLocale, targetLocaleCode, StringComparison.OrdinalIgnoreCase)
                ? 0
                : string.Equals(LocaleClassifier.NormalizeLocaleKey(dirLocale), targetNormKey, StringComparison.Ordinal)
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

    private static bool TrySplitAtLocaleDirectory(string resourcePath, out string prefixBeforeLocale, out string dirLocale)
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

    private static string NormalizePath(string resourcePath)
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

    private sealed record ActivePathInfo(
        string OriginalPath,
        string NormalizedPath,
        string? Skeleton,
        string? BundleSkeleton,
        bool IsGettextTemplate,
        string ContainerAndDirectory);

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
