using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Locara.Core;

namespace Locara.Desktop;

public partial class MainWindow
{
    private sealed record PreRunRoleDisplayItem(
        string RoleLabel,
        string ModelSummary,
        string CallsAndTokensSummary,
        string CostSummary,
        Brush CostBrush);

    private DispatcherTimer? costEstimateTimer;
    private int costEstimateGeneration;
    private readonly SemaphoreSlim costEstimateGate = new(1, 1);

    private void SchedulePreRunCostEstimate()
    {
        if (!IsLoaded || PreRunCostCard == null) return;
        UpdateCostDisclosure();
        costEstimateGeneration++;
        if (costEstimateTimer == null)
        {
            costEstimateTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(120)
            };
            costEstimateTimer.Tick += (_, _) =>
            {
                costEstimateTimer.Stop();
                _ = RefreshPreRunCostEstimateAsync();
            };
        }
        costEstimateTimer.Stop();
        costEstimateTimer.Start();
    }

    private ProviderOptions? TryReadConnectionForEstimate()
    {
        if (Provider?.SelectedItem == null) return null;
        int timeoutSeconds = 0;
        if (RequestTimeoutInput != null
            && int.TryParse((RequestTimeoutInput.Text ?? "").Trim(), out int parsedTimeout)
            && parsedTimeout > 0)
        {
            timeoutSeconds = Math.Clamp(parsedTimeout, ApiProvider.MinTimeoutSeconds, ApiProvider.MaxTimeoutSeconds);
        }

        int requests = int.MaxValue;
        int characters = int.MaxValue;
        if (UnlimitedBudget?.IsChecked != true &&
            (!int.TryParse(RequestBudget?.Text, out requests) || requests <= 0 ||
             !int.TryParse(CharacterBudget?.Text, out characters) || characters <= 0))
            return null;

        var options = new ProviderOptions(
            MaxRequests: requests,
            MaxCharacters: characters,
            Provider: Selected(Provider),
            Model: (Model?.Text ?? "").Trim(),
            ApiKey: "",
            BaseUrl: string.IsNullOrWhiteSpace(ApiUrl?.Text) ? null : ApiUrl.Text.Trim(),
            Region: (Region?.Text ?? "").Trim(),
            BatchSize: SelectedBatchSize(),
            CertificateSha256: (CertificateSha256?.Text ?? "").Trim(),
            JsonMode: JsonMode?.IsChecked == true,
            TimeoutSeconds: timeoutSeconds);
        try
        {
            ApiProvider.ResolveBaseAddress(options);
            return options;
        }
        catch
        {
            return null;
        }
    }

    private Dictionary<string, ProviderOptions> BuildProviderProfilesForEstimate(ProviderOptions primary)
    {
        var map = new Dictionary<string, ProviderOptions>(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in savedProfiles)
        {
            if (profile.Id == activeProfileId)
            {
                map[profile.Name] = primary;
                continue;
            }
            map[profile.Name] = new ProviderOptions(
                profile.Provider,
                profile.Model,
                "",
                profile.BaseUrl,
                profile.Region,
                BatchSize: primary.BatchSize,
                MaxCharacters: primary.MaxCharacters,
                MaxRequests: primary.MaxRequests,
                CertificateSha256: profile.CertificateSha256,
                JsonMode: profile.JsonMode,
                TimeoutSeconds: profile.TimeoutSeconds);
        }
        return map;
    }

    private void ResetPreRunCostEstimateUi(string headline, string detail, string scopeBadge = "")
    {
        if (PreRunCostCard == null) return;
        PlanRecommendation.Text = L("اختر اتصالاً جاهزاً أو استخدم المحرر أو المحادثة دون مفتاح.", "Use a configured connection, or start with the editor or chat without a key.");
        CostEstimateScopeBadge.Text = scopeBadge;
        CostEstimateHeadline.Text = headline;
        CostEstimateHeadline.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
        CostEstimateTokensText.Text = detail;
        CostEstimateTmPill.Visibility = Visibility.Collapsed;
        CostEstimateCachePill.Visibility = Visibility.Collapsed;
        CostEstimateSavingsPanel.Visibility = Visibility.Collapsed;
        CostEstimateSetPriceBtn.Visibility = Visibility.Collapsed;
        CostEstimateRolesList.ItemsSource = null;
        CostEstimateFooterNote.Text = "";
    }

    private async Task RefreshPreRunCostEstimateAsync()
    {
        if (!IsLoaded || PreRunCostCard == null) return;
        int generation = ++costEstimateGeneration;

        if (projectPath is not { } path)
        {
            ResetPreRunCostEstimateUi("—", StudioStrings.L("افتح مشروعاً لعرض تقدير التوكنز والتكلفة قبل البدء.", "Open a project to estimate tokens and cost."));
            return;
        }

        estimatedBatchCount = null;
        estimatedSupervisor = false;
        var primaryOptions = TryReadConnectionForEstimate();
        if (primaryOptions == null)
        {
            ResetPreRunCostEstimateUi("—", L("تحقق من عنوان الاتصال وحدود الميزانية في الإعدادات.", "Check the connection URL and limits in Settings to estimate cost."), L("· اتصال غير مكتمل", "· Setup required"));
            return;
        }

        string mode = TranslationMode?.SelectedValue as string ?? "all-pending";
        PreRunEstimateScope scope = mode switch
        {
            "review-drafts" => PreRunEstimateScope.ReviewDrafts,
            "editor-scope" => PreRunEstimateScope.ExplicitUnits,
            _ => PreRunEstimateScope.AllPending
        };
        bool reviewDrafts = scope == PreRunEstimateScope.ReviewDrafts;
        bool useSharedPrefill = !reviewDrafts && UseSharedMemoryPrefill?.IsChecked == true;
        var teamSettings = ReadInlineTeamSettings(reviewDrafts);
        var profiles = BuildProviderProfilesForEstimate(primaryOptions);
        var customPrices = new Dictionary<string, ModelPrice>(customModelPrices, StringComparer.OrdinalIgnoreCase);

        string search = Search?.Text ?? "";
        string filter = ReviewStatus;
        ContentCategory editorCat = ReadEditorCategoryFilter();
        HashSet<string>? editorIds = scope == PreRunEstimateScope.ExplicitUnits
            ? CaptureEditorUnitIdFilter(filter)
            : null;

        await costEstimateGate.WaitAsync();
        try
        {
            if (!IsLoaded || generation != costEstimateGeneration || projectPath != path) return;
            var result = await Task.Run(() =>
            {
                using var project = ProjectStore.OpenReadOnly(path);
                var projSettings = new ProjectSettings(project);
                if (projSettings.ScannedSource.Length == 0 || projSettings.ScannedSource != projSettings.Source)
                    return (Scanned: false, Estimate: (PreRunCostEstimate?)null);

                IReadOnlyList<Unit>? explicitUnits = null;
                if (scope == PreRunEstimateScope.ExplicitUnits)
                {
                    explicitUnits = project.FilteredUnits(
                        search, filter, editorIds, editorCat, projSettings.ScannedEngine, offset: 0, limit: -1);
                }

                SharedTranslationMemory? sharedTm = null;
                try
                {
                    if (useSharedPrefill)
                        sharedTm = SharedTranslationMemory.OpenExistingReadOnly();

                    var est = PreRunCostEstimator.Estimate(
                        store: project,
                        primaryOptions: primaryOptions,
                        teamSettings: teamSettings,
                        profiles: profiles,
                        scope: scope,
                        explicitUnits: explicitUnits,
                        includeSharedMemoryPrefill: useSharedPrefill,
                        sharedMemory: sharedTm,
                        customPrices: customPrices);
                    return (Scanned: true, Estimate: (PreRunCostEstimate?)est);
                }
                finally
                {
                    sharedTm?.Dispose();
                }
            });

            if (!IsLoaded || generation != costEstimateGeneration || projectPath != path)
                return;

            if (!result.Scanned || result.Estimate is not { } est)
            {
                ResetPreRunCostEstimateUi("—", StudioStrings.L("افحص ملفات اللعبة في المرحلة 1 لعرض تقدير التوكنز والتكلفة.", "Scan game files to estimate tokens and cost."), StudioStrings.L("· بانتظار الفحص", "· Waiting for scan"));
                return;
            }

            estimatedBatchCount = est.EstimatedBatches;
            estimatedSupervisor = est.Roles.Any(role => role.Role == "supervisor");
            RefreshStartButton();
            ApplyPreRunCostEstimateUi(est);
            if (est.TotalScopeUnits != 0) ShowRecommendedRoute(est, teamSettings);
        }
        catch
        {
            if (generation == costEstimateGeneration && projectPath == path)
                ResetPreRunCostEstimateUi("—", StudioStrings.L("تعذّر تحديث التقدير. أعد المحاولة عند انتهاء العملية الحالية.", "Estimate unavailable. Try again after the current operation."));
        }
        finally { costEstimateGate.Release(); }
    }

    private void ApplyPreRunCostEstimateUi(PreRunCostEstimate est)
    {
        if (est.TotalScopeUnits == 0)
        {
            ResetPreRunCostEstimateUi("$0.00", StudioStrings.L("لا توجد نصوص معلّقة في النطاق والفئات المختارة حالياً.", "No pending lines in the selected scope and categories."), StudioStrings.L("· 0 نص", "· 0 lines"));
            return;
        }

        if (est.UnitsToProcess == 0 && est.SharedTmMatchedUnits > 0)
        {
            CostEstimateScopeBadge.Text = (StudioStrings.English ? $"· {est.TotalScopeUnits:N0} lines (all in shared memory)" : $"· {est.TotalScopeUnits:N0} نص (الكل في الذاكرة المشتركة)");
            CostEstimateHeadline.Text = "$0.00";
            CostEstimateHeadline.SetResourceReference(TextBlock.ForegroundProperty, "SuccessFg");
            CostEstimateTokensText.Text = (StudioStrings.English ? $"Shared memory covers all {est.SharedTmMatchedUnits:N0} lines without using tokens." : $"جميع النصوص ({est.SharedTmMatchedUnits:N0}) ستُعبَّأ من الذاكرة المشتركة دون استهلاك توكنز.");
            ApplySavingsPills(est);
            CostEstimateSetPriceBtn.Visibility = Visibility.Collapsed;
            CostEstimateRolesList.ItemsSource = null;
            CostEstimateFooterNote.Text = StudioStrings.L("تقدير محلي فوري بدون إرسال أي بيانات أو قياس عن بُعد.", "Estimated locally. No data or telemetry sent.");
            return;
        }

        string modeLabel = est.Mode switch
        {
            "fast" => StudioStrings.L("سريع", "Fast"),
            "team" => StudioStrings.L("مراجعة شاملة", "Full review"),
            "review-drafts" => StudioStrings.L("تدقيق مسودات", "Draft review"),
            _ => StudioStrings.L("ذكي", "Smart")
        };
        CostEstimateScopeBadge.Text = (StudioStrings.English ? $"· {est.UnitsToProcess:N0} lines · {est.EstimatedBatches:N0} batches · {modeLabel} mode" : $"· {est.UnitsToProcess:N0} نص · {est.EstimatedBatches:N0} دفعة · وضع {modeLabel}");

        CostEstimateTokensText.Text = est.IsRange
            ? (StudioStrings.English ? $"Estimated tokens {est.MinTotalTokens:N0}–{est.MaxTotalTokens:N0} (input {est.MinInputTokens:N0}–{est.MaxInputTokens:N0} · output {est.MinOutputTokens:N0}–{est.MaxOutputTokens:N0})" : $"تقدير التوكنز: {est.MinTotalTokens:N0} – {est.MaxTotalTokens:N0} (دخل {est.MinInputTokens:N0}–{est.MaxInputTokens:N0} · خرج {est.MinOutputTokens:N0}–{est.MaxOutputTokens:N0})")
            : (StudioStrings.English ? $"Estimated tokens ~{est.MaxTotalTokens:N0} (input {est.MaxInputTokens:N0} · output {est.MaxOutputTokens:N0})" : $"تقدير التوكنز: ~{est.MaxTotalTokens:N0} (دخل {est.MaxInputTokens:N0} · خرج {est.MaxOutputTokens:N0})");

        if (English)
        {
            CostEstimateScopeBadge.Text = $"· {est.UnitsToProcess:N0} lines · {est.EstimatedBatches:N0} batches · {est.Mode}";
            CostEstimateTokensText.Text = est.IsRange
                ? $"Estimated tokens · {est.MinTotalTokens:N0}–{est.MaxTotalTokens:N0}"
                : $"Estimated tokens · {est.MaxTotalTokens:N0} ({est.MaxInputTokens:N0} in · {est.MaxOutputTokens:N0} out)";
        }

        if (est.IsAllLocalFree)
        {
            CostEstimateHeadline.Text = L("$0.00 (محلي)", "$0.00 (local)");
            CostEstimateHeadline.SetResourceReference(TextBlock.ForegroundProperty, "SuccessFg");
        }
        else if (est.HasUnknownPrice && est.MaxCostUsd <= 0)
        {
            CostEstimateHeadline.Text = L("حدّد السعر", "Set price");
            CostEstimateHeadline.SetResourceReference(TextBlock.ForegroundProperty, "WarningFg");
        }
        else
        {
            string plus = est.HasUnknownPrice ? "+" : "";
            CostEstimateHeadline.Text = est.IsRange
                ? $"~{FormatUsd(est.MinCostUsd)} – {FormatUsd(est.MaxCostUsd)}{plus}"
                : $"~{FormatUsd(est.MaxCostUsd)}{plus}";
            CostEstimateHeadline.SetResourceReference(TextBlock.ForegroundProperty, est.HasUnknownPrice ? "WarningFg" : "AccentIndicator");
        }

        CostEstimateSetPriceBtn.Visibility = !est.IsAllLocalFree && est.HasUnknownPrice
            ? Visibility.Visible
            : Visibility.Collapsed;

        ApplySavingsPills(est);

        var roleItems = new List<PreRunRoleDisplayItem>(est.Roles.Count);
        foreach (var r in est.Roles)
        {
            string modelSummary = $"{r.Provider} · {(string.IsNullOrWhiteSpace(r.Model) ? StudioStrings.L("(بدون نموذج)", "(no model)") : r.Model)}";
            long minTok = r.MinInputTokens + r.MinOutputTokens;
            long maxTok = r.MaxInputTokens + r.MaxOutputTokens;
            string callsTok = r.MinCalls == r.MaxCalls
                ? (StudioStrings.English ? $"{r.MaxCalls:N0} requests · {maxTok:N0} tokens" : $"{r.MaxCalls:N0} طلب · {maxTok:N0} توكن")
                : (StudioStrings.English ? $"{r.MinCalls:N0}–{r.MaxCalls:N0} requests · {minTok:N0}–{maxTok:N0} tokens" : $"{r.MinCalls:N0}–{r.MaxCalls:N0} طلب · {minTok:N0}–{maxTok:N0} توكن");
            string costText = r.IsLocalFree
                ? StudioStrings.L("محلي · $0.00", "Local · $0.00")
                : !r.HasPrice
                    ? StudioStrings.L("غير مسعّر", "Unpriced")
                    : r.MaxCostUsd - r.MinCostUsd >= 0.0001
                        ? $"~{FormatUsd(r.MinCostUsd)}–{FormatUsd(r.MaxCostUsd)}"
                        : $"~{FormatUsd(r.MaxCostUsd)}";
            Brush costBrush = r.IsLocalFree
                ? ResBrush("SuccessFg")
                : !r.HasPrice
                    ? ResBrush("WarningFg")
                    : ResBrush("TextPrimary");

            roleItems.Add(new PreRunRoleDisplayItem(English ? r.Role : r.RoleLabel, modelSummary, callsTok, costText, costBrush));
        }
        CostEstimateRolesList.ItemsSource = roleItems;

        var notes = new List<string>();
        if (est.IsAllLocalFree)
            notes.Add(StudioStrings.L("خادم محلي على localhost — مجاني بالكامل (التقدير لعدد التوكنز فقط).", "Localhost · no API charge. Only token volume is estimated."));
        else if (est.HasUnknownPrice && est.UnknownPriceModels.Count > 0)
            notes.Add((StudioStrings.English ? $"Missing local prices for {string.Join("، ", est.UnknownPriceModels)}. Add prices under Usage and cost." : $"نماذج بلا تسعير محلي: {string.Join("، ", est.UnknownPriceModels)} — أضف سعرها من «الاستهلاك والتكلفة»."));
        if (est.IsRange)
            notes.Add(StudioStrings.L("النطاق يعكس تدقيق الحوارات والشخصيات في الوضع الذكي مع تخطّي القوائم السليمة.", "The range includes optional dialogue and character review in smart mode."));
        if (est.AnthropicCacheSavedUsd >= 0.0001)
            notes.Add((StudioStrings.English ? $"Includes the Anthropic system prompt cache discount (~{FormatUsd(est.AnthropicCacheSavedUsd)})." : $"يتضمّن خصم التخزين المؤقت لتعليمات النظام في Anthropic (~{FormatUsd(est.AnthropicCacheSavedUsd)})."));
        notes.Add(StudioStrings.L("تقدير محلي تقريبي دون أي إرسال خارجي؛ قد تختلف الأرقام الفعلية تبعاً لطول الردود أو إعادة المحاولات.", "Approximate local estimate. Actual usage may vary. No data sent."));
        CostEstimateFooterNote.Text = string.Join(" · ", notes);
    }

    private void ApplySavingsPills(PreRunCostEstimate est)
    {
        bool showTm = est.SharedTmMatchedUnits > 0;
        if (showTm)
        {
            string usdPart = est.IsAllLocalFree || est.SharedTmSavedMaxUsd <= 0
                ? ""
                : est.SharedTmSavedMaxUsd - est.SharedTmSavedMinUsd >= 0.0001
                    ? $" (~{FormatUsd(est.SharedTmSavedMinUsd)}–{FormatUsd(est.SharedTmSavedMaxUsd)})"
                    : $" (~{FormatUsd(est.SharedTmSavedMaxUsd)})";
            CostEstimateTmText.Text = (StudioStrings.English ? $"Shared memory savings · -{est.SharedTmMatchedUnits:N0} lines{usdPart}" : $"توفير الذاكرة المشتركة: -{est.SharedTmMatchedUnits:N0} نص{usdPart}");
        }

        bool showCache = est.AnthropicCacheSavedUsd >= 0.0001;
        if (showCache)
            CostEstimateCacheText.Text = (StudioStrings.English ? $"Anthropic cache discount · -{FormatUsd(est.AnthropicCacheSavedUsd)}" : $"خصم كاش Anthropic: -{FormatUsd(est.AnthropicCacheSavedUsd)}");

        CostEstimateTmPill.Visibility = showTm ? Visibility.Visible : Visibility.Collapsed;
        CostEstimateCachePill.Visibility = showCache ? Visibility.Visible : Visibility.Collapsed;
        CostEstimateSavingsPanel.Visibility = (showTm || showCache) ? Visibility.Visible : Visibility.Collapsed;
    }
}
