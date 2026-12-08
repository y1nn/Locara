using System.Globalization;

namespace Locara.Core;

public enum PreRunEstimateScope
{
    AllPending = 0,
    ReviewDrafts = 1,
    ExplicitUnits = 2
}

public sealed record PreRunRoleEstimate(
    string Role,
    string RoleLabel,
    string Provider,
    string Model,
    bool IsLocalFree,
    bool HasPrice,
    int MinCalls,
    int MaxCalls,
    long MinInputTokens,
    long MaxInputTokens,
    long MinOutputTokens,
    long MaxOutputTokens,
    double MinCostUsd,
    double MaxCostUsd,
    double AnthropicCacheSavedUsd);

public sealed record PreRunCostEstimate(
    PreRunEstimateScope Scope,
    string Mode,
    int TotalScopeUnits,
    int SharedTmMatchedUnits,
    int SharedTmSavedCharacters,
    int UnitsToProcess,
    int EstimatedBatches,
    long MinInputTokens,
    long MaxInputTokens,
    long MinOutputTokens,
    long MaxOutputTokens,
    long MinTotalTokens,
    long MaxTotalTokens,
    double MinCostUsd,
    double MaxCostUsd,
    double SharedTmSavedMinUsd,
    double SharedTmSavedMaxUsd,
    double AnthropicCacheSavedUsd,
    bool IsRange,
    bool IsAllLocalFree,
    bool HasAnyLocalRoute,
    bool HasUnknownPrice,
    IReadOnlyList<string> UnknownPriceModels,
    IReadOnlyList<PreRunRoleEstimate> Roles);

/// <summary>
/// Deterministic, zero-telemetry pre-run token and USD cost estimator for Stage 2 Bot Studio.
/// Mirrors <see cref="TranslationTeam"/> batching, role routing, Shared TM prefill eligibility,
/// Smart QA review ratios, local LLM zero-cost detection, and Anthropic prompt caching discounts.
/// </summary>
public static class PreRunCostEstimator
{
    private const int MaxBatchCharacters = 8000;

    public static PreRunCostEstimate Estimate(
        ProjectStore store,
        ProviderOptions primaryOptions,
        TeamSettings teamSettings,
        IReadOnlyDictionary<string, ProviderOptions>? profiles = null,
        PreRunEstimateScope scope = PreRunEstimateScope.AllPending,
        IReadOnlyList<Unit>? explicitUnits = null,
        bool includeSharedMemoryPrefill = true,
        SharedTranslationMemory? sharedMemory = null,
        IReadOnlyDictionary<string, ModelPrice>? customPrices = null,
        bool? hasExistingWorldBrief = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(primaryOptions);
        ArgumentNullException.ThrowIfNull(teamSettings);

        var projSettings = new ProjectSettings(store);
        string engine = projSettings.ScannedEngine;
        var manualGlossary = store.Glossary();
        var runner = new TranslationRunner(store);

        bool reviewDrafts = scope == PreRunEstimateScope.ReviewDrafts || teamSettings.ReviewDrafts;
        List<Unit> scopedUnits = scope switch
        {
            PreRunEstimateScope.ReviewDrafts => TranslationRunner.FilterUnitsByProjectCategories(
                store,
                store.Units(limit: -1, status: "review"))
                .Where(u => !string.IsNullOrWhiteSpace(u.Target))
                .ToList(),
            PreRunEstimateScope.ExplicitUnits when explicitUnits != null => reviewDrafts
                ? explicitUnits.Where(u => (u.Status is "translated" or "imported" || (teamSettings.IncludeApproved && u.Status == "approved"))
                    && !string.IsNullOrWhiteSpace(u.Target)).ToList()
                : explicitUnits.Where(u => u.Status == "pending").ToList(),
            PreRunEstimateScope.ExplicitUnits => [],
            _ => runner.ResolveProjectPendingUnits()
        };

        SharedMemoryPrefillEstimate? tmEstimate = null;
        if (includeSharedMemoryPrefill && !reviewDrafts && sharedMemory != null && scopedUnits.Count > 0)
        {
            var compiledGlossary = GlossaryConsistencyChecker.Compile(manualGlossary);
            tmEstimate = sharedMemory.EstimatePrefill(scopedUnits, engine, compiledGlossary);
        }

        bool hasBrief = hasExistingWorldBrief ?? !string.IsNullOrWhiteSpace(projSettings.WorldBrief);
        return EstimateUnits(
            scopedUnits,
            engine,
            manualGlossary,
            primaryOptions,
            teamSettings,
            profiles,
            scope,
            tmEstimate,
            customPrices,
            hasBrief);
    }

    public static PreRunCostEstimate EstimateUnits(
        IReadOnlyList<Unit> scopedUnits,
        string engine,
        IReadOnlyDictionary<string, string> manualGlossary,
        ProviderOptions primaryOptions,
        TeamSettings teamSettings,
        IReadOnlyDictionary<string, ProviderOptions>? profiles = null,
        PreRunEstimateScope scope = PreRunEstimateScope.AllPending,
        SharedMemoryPrefillEstimate? tmEstimate = null,
        IReadOnlyDictionary<string, ModelPrice>? customPrices = null,
        bool hasExistingWorldBrief = false)
    {
        ArgumentNullException.ThrowIfNull(scopedUnits);
        ArgumentNullException.ThrowIfNull(primaryOptions);
        ArgumentNullException.ThrowIfNull(teamSettings);

        bool reviewDrafts = scope == PreRunEstimateScope.ReviewDrafts || teamSettings.ReviewDrafts;
        string effectiveMode = reviewDrafts
            ? "review-drafts"
            : teamSettings.FastMode
                ? "fast"
                : teamSettings.SmartReview
                    ? "smart"
                    : "team";

        var distinctUnits = scopedUnits.DistinctBy(u => u.Id).ToList();
        int totalScopeUnits = distinctUnits.Count;

        var matchedIds = !reviewDrafts && tmEstimate != null ? tmEstimate.MatchedUnitIds : null;
        int tmMatchedUnits = matchedIds?.Count ?? 0;
        int tmSavedChars = !reviewDrafts && tmEstimate != null ? tmEstimate.SavedCharacters : 0;

        var remainingUnits = matchedIds is { Count: > 0 }
            ? distinctUnits.Where(u => !matchedIds.Contains(u.Id)).ToList()
            : distinctUnits;

        if (remainingUnits.Count == 0)
        {
            var (tmSaveMin, tmSaveMax) = ComputeSharedTmSavings(
                distinctUnits, matchedIds, tmSavedChars, engine, effectiveMode,
                primaryOptions, teamSettings, profiles, customPrices);
            return new PreRunCostEstimate(
                Scope: scope,
                Mode: effectiveMode,
                TotalScopeUnits: totalScopeUnits,
                SharedTmMatchedUnits: tmMatchedUnits,
                SharedTmSavedCharacters: tmSavedChars,
                UnitsToProcess: 0,
                EstimatedBatches: 0,
                MinInputTokens: 0,
                MaxInputTokens: 0,
                MinOutputTokens: 0,
                MaxOutputTokens: 0,
                MinTotalTokens: 0,
                MaxTotalTokens: 0,
                MinCostUsd: 0,
                MaxCostUsd: 0,
                SharedTmSavedMinUsd: tmSaveMin,
                SharedTmSavedMaxUsd: tmSaveMax,
                AnthropicCacheSavedUsd: 0,
                IsRange: false,
                IsAllLocalFree: LocalLlmPresets.IsLocalEndpoint(primaryOptions),
                HasAnyLocalRoute: LocalLlmPresets.IsLocalEndpoint(primaryOptions),
                HasUnknownPrice: false,
                UnknownPriceModels: [],
                Roles: []);
        }

        // Partition remaining units identically to TranslationTeam.Capture
        var batches = PartitionBatches(remainingUnits, primaryOptions, teamSettings);
        int batchCount = batches.Count;
        int sectionCount = batches.Select(b => b.Section).Distinct(StringComparer.Ordinal).Count();
        int requestedWorkers = teamSettings.Workers > 0 ? teamSettings.Workers : 4;
        int effectiveWorkers = Math.Clamp(requestedWorkers, 1, Math.Max(1, Math.Min(16, batchCount)));

        var roles = new List<PreRunRoleEstimate>();
        var unknownModels = new List<string>();
        var unknownSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TrackUnknown(string model)
        {
            string m = string.IsNullOrWhiteSpace(model) ? "(بدون نموذج)" : model.Trim();
            if (unknownSeen.Add(m))
                unknownModels.Add(m);
        }

        // 1. Lore Scout / Supervisor (runs once when not fast/review-drafts, no existing brief, and >= 12 units or > 1 section)
        if (!reviewDrafts && !teamSettings.FastMode && !hasExistingWorldBrief && (remainingUnits.Count >= 12 || sectionCount > 1))
        {
            var supRoute = TranslationTeam.ResolveRoleRoute(teamSettings, primaryOptions, profiles, "supervisor");
            long supSysTokens = EstimateArabicTokens(TranslationTeam.PromptPreview("supervisor", teamSettings).Length);
            long supDynTokens = Math.Min(4500, 600 + sectionCount * 60L + Math.Min(remainingUnits.Count, 40) * 30L);
            long supIn = supSysTokens + supDynTokens;
            long supOut = Math.Min(1800, 400 + sectionCount * 45L);
            var supEstimate = BuildRoleEstimate(
                role: "supervisor",
                roleLabel: "بوت الكشّاف والعالم",
                route: supRoute,
                systemTokensPerCall: supSysTokens,
                minDynamicInputTotal: supDynTokens,
                maxDynamicInputTotal: supDynTokens,
                minOutputTotal: supOut,
                maxOutputTotal: supOut,
                minCalls: 1,
                maxCalls: 1,
                workersForCache: 1,
                customPrices: customPrices);
            roles.Add(supEstimate);
            if (!supEstimate.HasPrice) TrackUnknown(supRoute.Model);
        }

        // 2. Translator (active in fast, smart, and team)
        if (!reviewDrafts)
        {
            long trSysTokens = EstimateArabicTokens(TranslationTeam.PromptPreview("translator", teamSettings).Length);
            var trRoutes = ResolveWorkerRoutes("translator", effectiveWorkers, teamSettings, primaryOptions, profiles);

            // Distribute batches across workers in round-robin to mirror lane/worker distribution
            var trMinCost = 0.0;
            var trMaxCost = 0.0;
            var trCacheSaved = 0.0;
            long trInTotal = 0;
            long trOutTotal = 0;
            bool trAnyLocal = false;
            bool trAllLocal = true;
            bool trAllPriced = true;

            var byRoute = GroupBatchesByWorkerRoute(batches, trRoutes);
            foreach (var group in byRoute)
            {
                int calls = group.Batches.Count;
                if (calls == 0) continue;
                int rows = group.Batches.Sum(b => b.RowCount);
                int chars = group.Batches.Sum(b => b.SourceChars);
                long dynIn = EstimateSourceTokens(chars) + (rows * 14L) + (calls * 220L);
                long outTok = (long)Math.Ceiling(EstimateSourceTokens(chars) * 1.8) + (rows * 10L) + (calls * 40L);
                var part = BuildRoleEstimate(
                    role: "translator",
                    roleLabel: "بوتات المشاهد (المترجم)",
                    route: group.Route,
                    systemTokensPerCall: trSysTokens,
                    minDynamicInputTotal: dynIn,
                    maxDynamicInputTotal: dynIn,
                    minOutputTotal: outTok,
                    maxOutputTotal: outTok,
                    minCalls: calls,
                    maxCalls: calls,
                    workersForCache: Math.Max(1, group.WorkerCount),
                    customPrices: customPrices);
                trInTotal += part.MinInputTokens;
                trOutTotal += part.MinOutputTokens;
                trMinCost += part.MinCostUsd;
                trMaxCost += part.MaxCostUsd;
                trCacheSaved += part.AnthropicCacheSavedUsd;
                trAnyLocal |= part.IsLocalFree;
                trAllLocal &= part.IsLocalFree;
                trAllPriced &= part.HasPrice;
                if (!part.HasPrice) TrackUnknown(group.Route.Model);
            }

            var primaryTr = trRoutes[0];
            string trModelDisplay = byRoute.Count > 1 ? $"{primaryTr.Model} (+{byRoute.Count - 1})" : primaryTr.Model;
            roles.Add(new PreRunRoleEstimate(
                Role: "translator",
                RoleLabel: "بوتات المشاهد (المترجم)",
                Provider: primaryTr.Provider,
                Model: trModelDisplay,
                IsLocalFree: trAllLocal && trAnyLocal,
                HasPrice: trAllPriced,
                MinCalls: batchCount,
                MaxCalls: batchCount,
                MinInputTokens: trInTotal,
                MaxInputTokens: trInTotal,
                MinOutputTokens: trOutTotal,
                MaxOutputTokens: trOutTotal,
                MinCostUsd: trMinCost,
                MaxCostUsd: trMaxCost,
                AnthropicCacheSavedUsd: trCacheSaved));
        }

        // 3. Reviewer (active in review-drafts, team, and smart)
        if (effectiveMode is "review-drafts" or "team" or "smart")
        {
            var (lowRatio, highRatio) = effectiveMode == "smart"
                ? ComputeSmartReviewRatios(remainingUnits, engine)
                : (1.0, 1.0);

            int minReviewCalls = lowRatio <= 0 ? 0 : Math.Max(1, (int)Math.Ceiling(batchCount * lowRatio));
            int maxReviewCalls = highRatio <= 0 ? 0 : Math.Max(1, (int)Math.Ceiling(batchCount * highRatio));
            minReviewCalls = Math.Min(minReviewCalls, batchCount);
            maxReviewCalls = Math.Clamp(maxReviewCalls, minReviewCalls, batchCount);

            if (maxReviewCalls > 0)
            {
                long rvSysTokens = EstimateArabicTokens(TranslationTeam.PromptPreview("reviewer", teamSettings).Length);
                var rvRoutes = ResolveWorkerRoutes("reviewer", effectiveWorkers, teamSettings, primaryOptions, profiles);
                var byRoute = GroupBatchesByWorkerRoute(batches, rvRoutes);

                double rvMinCost = 0.0, rvMaxCost = 0.0, rvCacheSaved = 0.0;
                long rvMinIn = 0, rvMaxIn = 0, rvMinOut = 0, rvMaxOut = 0;
                bool rvAnyLocal = false, rvAllLocal = true, rvAllPriced = true;

                foreach (var group in byRoute)
                {
                    int groupBatches = group.Batches.Count;
                    if (groupBatches == 0) continue;
                    int rows = group.Batches.Sum(b => b.RowCount);
                    int chars = group.Batches.Sum(b => b.SourceChars);
                    long fullDynIn = EstimateSourceTokens(chars) + (long)Math.Ceiling(EstimateSourceTokens(chars) * 1.8)
                        + (rows * 22L) + (groupBatches * 180L);
                    long fullOut = (rows * 14L) + (groupBatches * 60L);

                    int gMinCalls = lowRatio <= 0 ? 0 : Math.Min(groupBatches, Math.Max(1, (int)Math.Ceiling(groupBatches * lowRatio)));
                    int gMaxCalls = highRatio <= 0 ? 0 : Math.Clamp((int)Math.Ceiling(groupBatches * highRatio), gMinCalls, groupBatches);

                    long gMinDynIn = (long)Math.Round(fullDynIn * lowRatio);
                    long gMaxDynIn = (long)Math.Round(fullDynIn * highRatio);
                    long gMinOut = (long)Math.Round(fullOut * lowRatio);
                    long gMaxOut = (long)Math.Round(fullOut * highRatio);

                    var part = BuildRoleEstimate(
                        role: "reviewer",
                        roleLabel: "بوت المدقق الذكي",
                        route: group.Route,
                        systemTokensPerCall: rvSysTokens,
                        minDynamicInputTotal: gMinDynIn,
                        maxDynamicInputTotal: gMaxDynIn,
                        minOutputTotal: gMinOut,
                        maxOutputTotal: gMaxOut,
                        minCalls: gMinCalls,
                        maxCalls: gMaxCalls,
                        workersForCache: Math.Max(1, group.WorkerCount),
                        customPrices: customPrices);

                    rvMinIn += part.MinInputTokens;
                    rvMaxIn += part.MaxInputTokens;
                    rvMinOut += part.MinOutputTokens;
                    rvMaxOut += part.MaxOutputTokens;
                    rvMinCost += part.MinCostUsd;
                    rvMaxCost += part.MaxCostUsd;
                    rvCacheSaved += part.AnthropicCacheSavedUsd;
                    rvAnyLocal |= part.IsLocalFree;
                    rvAllLocal &= part.IsLocalFree;
                    rvAllPriced &= part.HasPrice;
                    if (!part.HasPrice) TrackUnknown(group.Route.Model);
                }

                var primaryRv = rvRoutes[0];
                string rvModelDisplay = byRoute.Count > 1 ? $"{primaryRv.Model} (+{byRoute.Count - 1})" : primaryRv.Model;
                roles.Add(new PreRunRoleEstimate(
                    Role: "reviewer",
                    RoleLabel: "بوت المدقق الذكي",
                    Provider: primaryRv.Provider,
                    Model: rvModelDisplay,
                    IsLocalFree: rvAllLocal && rvAnyLocal,
                    HasPrice: rvAllPriced,
                    MinCalls: minReviewCalls,
                    MaxCalls: maxReviewCalls,
                    MinInputTokens: rvMinIn,
                    MaxInputTokens: rvMaxIn,
                    MinOutputTokens: rvMinOut,
                    MaxOutputTokens: rvMaxOut,
                    MinCostUsd: rvMinCost,
                    MaxCostUsd: rvMaxCost,
                    AnthropicCacheSavedUsd: rvCacheSaved));
            }
        }

        long totalMinIn = roles.Sum(r => r.MinInputTokens);
        long totalMaxIn = roles.Sum(r => r.MaxInputTokens);
        long totalMinOut = roles.Sum(r => r.MinOutputTokens);
        long totalMaxOut = roles.Sum(r => r.MaxOutputTokens);
        long totalMinTok = totalMinIn + totalMinOut;
        long totalMaxTok = totalMaxIn + totalMaxOut;
        double totalMinCost = roles.Sum(r => r.MinCostUsd);
        double totalMaxCost = roles.Sum(r => r.MaxCostUsd);
        double totalCacheSaved = roles.Sum(r => r.AnthropicCacheSavedUsd);

        bool allLocalFree = roles.Count > 0 && roles.All(r => r.IsLocalFree);
        bool anyLocalRoute = roles.Any(r => r.IsLocalFree);
        bool hasUnknownPrice = roles.Any(r => !r.HasPrice);
        bool isRange = effectiveMode == "smart"
            && (totalMaxTok > totalMinTok || (totalMaxCost - totalMinCost) >= 0.0001);

        var (savedMinUsd, savedMaxUsd) = ComputeSharedTmSavings(
            distinctUnits, matchedIds, tmSavedChars, engine, effectiveMode,
            primaryOptions, teamSettings, profiles, customPrices);

        return new PreRunCostEstimate(
            Scope: scope,
            Mode: effectiveMode,
            TotalScopeUnits: totalScopeUnits,
            SharedTmMatchedUnits: tmMatchedUnits,
            SharedTmSavedCharacters: tmSavedChars,
            UnitsToProcess: remainingUnits.Count,
            EstimatedBatches: batchCount,
            MinInputTokens: totalMinIn,
            MaxInputTokens: totalMaxIn,
            MinOutputTokens: totalMinOut,
            MaxOutputTokens: totalMaxOut,
            MinTotalTokens: totalMinTok,
            MaxTotalTokens: totalMaxTok,
            MinCostUsd: totalMinCost,
            MaxCostUsd: totalMaxCost,
            SharedTmSavedMinUsd: savedMinUsd,
            SharedTmSavedMaxUsd: savedMaxUsd,
            AnthropicCacheSavedUsd: totalCacheSaved,
            IsRange: isRange,
            IsAllLocalFree: allLocalFree,
            HasAnyLocalRoute: anyLocalRoute,
            HasUnknownPrice: hasUnknownPrice,
            UnknownPriceModels: unknownModels,
            Roles: roles);
    }

    internal static long EstimateSourceTokens(int chars) =>
        chars <= 0 ? 0 : (long)Math.Ceiling(chars / 3.8);

    internal static long EstimateArabicTokens(int chars) =>
        chars <= 0 ? 0 : (long)Math.Ceiling(chars / 2.5);

    private sealed record BatchStat(string Section, int RowCount, int SourceChars);

    private static List<BatchStat> PartitionBatches(
        List<Unit> units,
        ProviderOptions primaryOptions,
        TeamSettings teamSettings)
    {
        int chunkSize = Math.Clamp(teamSettings.BatchSize > 0 ? teamSettings.BatchSize : primaryOptions.BatchSize, 1, 80);
        var locatorOrder = StringComparer.Create(CultureInfo.InvariantCulture, CompareOptions.NumericOrdering);
        var sections = units.GroupBy(TranslationTeam.SectionName, StringComparer.Ordinal).ToArray();
        var batches = new List<BatchStat>();

        foreach (var section in sections)
        {
            int currentCount = 0;
            int currentChars = 0;
            foreach (var row in section.OrderBy(r => r.Locator, locatorOrder))
            {
                if (currentCount > 0 && (currentCount >= chunkSize || currentChars + row.Source.Length > MaxBatchCharacters))
                {
                    batches.Add(new BatchStat(section.Key, currentCount, currentChars));
                    currentCount = 0;
                    currentChars = 0;
                }
                currentCount++;
                currentChars += row.Source.Length;
            }
            if (currentCount > 0)
                batches.Add(new BatchStat(section.Key, currentCount, currentChars));
        }

        return batches;
    }

    private static (double LowRatio, double HighRatio) ComputeSmartReviewRatios(List<Unit> units, string engine)
    {
        if (units.Count == 0) return (0, 0);
        int definiteReviewCount = 0;
        foreach (var unit in units)
        {
            ContentCategory cat = ContentCategoryClassifier.ClassifyUnit(unit, engine);
            if (cat == ContentCategory.DialogueAndSubtitles
                || GameTermMiner.TryExtractSpeaker(unit.Source, unit.Context, out _))
            {
                definiteReviewCount++;
            }
        }
        double lowRatio = (double)definiteReviewCount / units.Count;
        int highCount = Math.Min(units.Count,
            definiteReviewCount + (int)Math.Ceiling((units.Count - definiteReviewCount) * 0.35));
        double highRatio = (double)highCount / units.Count;
        return (lowRatio, highRatio);
    }

    private static List<(string Provider, string Model, ProviderOptions Options)> ResolveWorkerRoutes(
        string role,
        int effectiveWorkers,
        TeamSettings settings,
        ProviderOptions primary,
        IReadOnlyDictionary<string, ProviderOptions>? profiles)
    {
        var list = new List<(string Provider, string Model, ProviderOptions Options)>(effectiveWorkers);
        for (int w = 1; w <= effectiveWorkers; w++)
            list.Add(TranslationTeam.ResolveRoleRoute(settings, primary, profiles, role, workerId: w));
        return list;
    }

    private static List<((string Provider, string Model, ProviderOptions Options) Route, int WorkerCount, List<BatchStat> Batches)>
        GroupBatchesByWorkerRoute(
            List<BatchStat> batches,
            List<(string Provider, string Model, ProviderOptions Options)> workerRoutes)
    {
        int workers = Math.Max(1, workerRoutes.Count);
        var workerBuckets = new List<BatchStat>[workers];
        for (int i = 0; i < workers; i++)
            workerBuckets[i] = [];

        for (int i = 0; i < batches.Count; i++)
            workerBuckets[i % workers].Add(batches[i]);

        var grouped = new Dictionary<string, ((string Provider, string Model, ProviderOptions Options) Route, int WorkerCount, List<BatchStat> Batches)>(StringComparer.Ordinal);
        for (int i = 0; i < workers; i++)
        {
            var route = workerRoutes[i];
            string key = $"{route.Provider.ToLowerInvariant()}\n{route.Options.BaseUrl ?? ""}\n{route.Model}";
            if (!grouped.TryGetValue(key, out var existing))
            {
                grouped[key] = (route, 1, [.. workerBuckets[i]]);
            }
            else
            {
                existing.Batches.AddRange(workerBuckets[i]);
                grouped[key] = (existing.Route, existing.WorkerCount + 1, existing.Batches);
            }
        }

        return grouped.Values.ToList();
    }

    private static PreRunRoleEstimate BuildRoleEstimate(
        string role,
        string roleLabel,
        (string Provider, string Model, ProviderOptions Options) route,
        long systemTokensPerCall,
        long minDynamicInputTotal,
        long maxDynamicInputTotal,
        long minOutputTotal,
        long maxOutputTotal,
        int minCalls,
        int maxCalls,
        int workersForCache,
        IReadOnlyDictionary<string, ModelPrice>? customPrices)
    {
        long minIn = (minCalls * systemTokensPerCall) + minDynamicInputTotal;
        long maxIn = (maxCalls * systemTokensPerCall) + maxDynamicInputTotal;
        bool isLocal = LocalLlmPresets.IsLocalEndpoint(route.Options);
        if (isLocal)
        {
            return new PreRunRoleEstimate(
                Role: role,
                RoleLabel: roleLabel,
                Provider: route.Provider,
                Model: route.Model,
                IsLocalFree: true,
                HasPrice: true,
                MinCalls: minCalls,
                MaxCalls: maxCalls,
                MinInputTokens: minIn,
                MaxInputTokens: maxIn,
                MinOutputTokens: minOutputTotal,
                MaxOutputTokens: maxOutputTotal,
                MinCostUsd: 0.0,
                MaxCostUsd: 0.0,
                AnthropicCacheSavedUsd: 0.0);
        }

        ModelPrice? price = ModelPricing.ResolvePrice(route.Model, customPrices);
        if (price == null)
        {
            return new PreRunRoleEstimate(
                Role: role,
                RoleLabel: roleLabel,
                Provider: route.Provider,
                Model: route.Model,
                IsLocalFree: false,
                HasPrice: false,
                MinCalls: minCalls,
                MaxCalls: maxCalls,
                MinInputTokens: minIn,
                MaxInputTokens: maxIn,
                MinOutputTokens: minOutputTotal,
                MaxOutputTokens: maxOutputTotal,
                MinCostUsd: 0.0,
                MaxCostUsd: 0.0,
                AnthropicCacheSavedUsd: 0.0);
        }

        double outRate = Math.Max(0, price.OutputPerMillion) / 1_000_000.0;
        bool isAnthropic = string.Equals(route.Provider, "anthropic", StringComparison.OrdinalIgnoreCase);

        double minInCost, maxInCost, cacheSaved;
        if (isAnthropic)
        {
            double inRate = Math.Max(0, price.InputPerMillion) / 1_000_000.0;
            long minAvgDyn = minCalls > 0 ? minDynamicInputTotal / minCalls : 0;
            long maxAvgDyn = maxCalls > 0 ? maxDynamicInputTotal / maxCalls : 0;
            long minDynRem = minCalls > 0 ? minDynamicInputTotal - (minAvgDyn * minCalls) : minDynamicInputTotal;
            long maxDynRem = maxCalls > 0 ? maxDynamicInputTotal - (maxAvgDyn * maxCalls) : maxDynamicInputTotal;
            var (minCached, _, minSaved) = ModelPricing.EstimateAnthropicCachedInputCost(
                systemTokensPerCall, minAvgDyn, minCalls, workersForCache, price);
            var (maxCached, _, _) = ModelPricing.EstimateAnthropicCachedInputCost(
                systemTokensPerCall, maxAvgDyn, maxCalls, workersForCache, price);
            minInCost = minCached + (minDynRem * inRate);
            maxInCost = maxCached + (maxDynRem * inRate);
            cacheSaved = minSaved;
        }
        else
        {
            double inRate = Math.Max(0, price.InputPerMillion) / 1_000_000.0;
            minInCost = minIn * inRate;
            maxInCost = maxIn * inRate;
            cacheSaved = 0.0;
        }

        double minCost = minInCost + (minOutputTotal * outRate);
        double maxCost = maxInCost + (maxOutputTotal * outRate);

        return new PreRunRoleEstimate(
            Role: role,
            RoleLabel: roleLabel,
            Provider: route.Provider,
            Model: route.Model,
            IsLocalFree: false,
            HasPrice: true,
            MinCalls: minCalls,
            MaxCalls: maxCalls,
            MinInputTokens: minIn,
            MaxInputTokens: maxIn,
            MinOutputTokens: minOutputTotal,
            MaxOutputTokens: maxOutputTotal,
            MinCostUsd: minCost,
            MaxCostUsd: maxCost,
            AnthropicCacheSavedUsd: cacheSaved);
    }

    private static (double MinSavedUsd, double MaxSavedUsd) ComputeSharedTmSavings(
        List<Unit> distinctUnits,
        HashSet<string>? matchedIds,
        int tmSavedChars,
        string engine,
        string effectiveMode,
        ProviderOptions primaryOptions,
        TeamSettings teamSettings,
        IReadOnlyDictionary<string, ProviderOptions>? profiles,
        IReadOnlyDictionary<string, ModelPrice>? customPrices)
    {
        if (matchedIds == null || matchedIds.Count == 0 || tmSavedChars <= 0 || effectiveMode == "review-drafts")
            return (0.0, 0.0);

        int tmUnitsCount = matchedIds.Count;
        long srcTokens = EstimateSourceTokens(tmSavedChars);
        long trIn = srcTokens + (tmUnitsCount * 14L);
        long trOut = (long)Math.Ceiling(srcTokens * 1.8) + (tmUnitsCount * 10L);

        double trCost = 0.0;
        var trRoute = TranslationTeam.ResolveRoleRoute(teamSettings, primaryOptions, profiles, "translator");
        if (!LocalLlmPresets.IsLocalEndpoint(trRoute.Options))
        {
            var price = ModelPricing.ResolvePrice(trRoute.Model, customPrices);
            if (price != null)
            {
                trCost = (trIn / 1_000_000.0) * Math.Max(0, price.InputPerMillion)
                       + (trOut / 1_000_000.0) * Math.Max(0, price.OutputPerMillion);
            }
        }

        double rvMinCost = 0.0, rvMaxCost = 0.0;
        if (effectiveMode is "team" or "smart")
        {
            var rvRoute = TranslationTeam.ResolveRoleRoute(teamSettings, primaryOptions, profiles, "reviewer");
            if (!LocalLlmPresets.IsLocalEndpoint(rvRoute.Options))
            {
                var rvPrice = ModelPricing.ResolvePrice(rvRoute.Model, customPrices);
                if (rvPrice != null)
                {
                    long rvFullIn = srcTokens + (long)Math.Ceiling(srcTokens * 1.8) + (tmUnitsCount * 22L);
                    long rvFullOut = tmUnitsCount * 14L;
                    double rvFullCost = (rvFullIn / 1_000_000.0) * Math.Max(0, rvPrice.InputPerMillion)
                                      + (rvFullOut / 1_000_000.0) * Math.Max(0, rvPrice.OutputPerMillion);
                    if (effectiveMode == "team")
                    {
                        rvMinCost = rvFullCost;
                        rvMaxCost = rvFullCost;
                    }
                    else
                    {
                        var tmUnits = distinctUnits.Where(u => matchedIds.Contains(u.Id)).ToList();
                        var (low, high) = ComputeSmartReviewRatios(tmUnits, engine);
                        rvMinCost = rvFullCost * low;
                        rvMaxCost = rvFullCost * high;
                    }
                }
            }
        }

        return (trCost + rvMinCost, trCost + rvMaxCost);
    }
}
