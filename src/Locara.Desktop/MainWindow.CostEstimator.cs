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
                string activeName = string.IsNullOrWhiteSpace(ProfileNameInput?.Text)
                    ? profile.Name
                    : ProfileNameInput.Text.Trim();
                map[activeName] = primary;
                if (!activeName.Equals(profile.Name, StringComparison.OrdinalIgnoreCase))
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
            ResetPreRunCostEstimateUi("—", "افتح مشروعاً لعرض تقدير التوكنز والتكلفة قبل البدء.");
            return;
        }

        var primaryOptions = TryReadConnectionForEstimate();
        if (primaryOptions == null)
        {
            ResetPreRunCostEstimateUi("—", "أكمل عنوان API الصالح في «الإعدادات ← الاتصال» لعرض تقدير التكلفة.", "· اتصال غير مكتمل");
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
                using var project = new ProjectStore(path);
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
                        sharedTm = SharedTranslationMemory.OpenDefault();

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
                ResetPreRunCostEstimateUi("—", "افحص ملفات اللعبة في المرحلة 1 لعرض تقدير التوكنز والتكلفة.", "· بانتظار الفحص");
                return;
            }

            ApplyPreRunCostEstimateUi(est);
        }
        catch
        {
            if (generation == costEstimateGeneration && projectPath == path)
                ResetPreRunCostEstimateUi("—", "تعذّر تحديث التقدير. أعد المحاولة عند انتهاء العملية الحالية.");
        }
        finally { costEstimateGate.Release(); }
    }

    private void ApplyPreRunCostEstimateUi(PreRunCostEstimate est)
    {
        if (est.TotalScopeUnits == 0)
        {
            ResetPreRunCostEstimateUi("$0.00", "لا توجد نصوص معلّقة في النطاق والفئات المختارة حالياً.", "· 0 نص");
            return;
        }

        if (est.UnitsToProcess == 0 && est.SharedTmMatchedUnits > 0)
        {
            CostEstimateScopeBadge.Text = $"· {est.TotalScopeUnits:N0} نص (الكل في الذاكرة المشتركة)";
            CostEstimateHeadline.Text = "$0.00";
            CostEstimateHeadline.SetResourceReference(TextBlock.ForegroundProperty, "SuccessFg");
            CostEstimateTokensText.Text = $"جميع النصوص ({est.SharedTmMatchedUnits:N0}) ستُعبَّأ من الذاكرة المشتركة دون استهلاك توكنز.";
            ApplySavingsPills(est);
            CostEstimateSetPriceBtn.Visibility = Visibility.Collapsed;
            CostEstimateRolesList.ItemsSource = null;
            CostEstimateFooterNote.Text = "تقدير محلي فوري بدون إرسال أي بيانات أو قياس عن بُعد.";
            return;
        }

        string modeLabel = est.Mode switch
        {
            "fast" => "سريع",
            "team" => "مراجعة شاملة",
            "review-drafts" => "تدقيق مسودات",
            _ => "ذكي"
        };
        CostEstimateScopeBadge.Text = $"· {est.UnitsToProcess:N0} نص · {est.EstimatedBatches:N0} دفعة · وضع {modeLabel}";

        CostEstimateTokensText.Text = est.IsRange
            ? $"تقدير التوكنز: {est.MinTotalTokens:N0} – {est.MaxTotalTokens:N0} (دخل {est.MinInputTokens:N0}–{est.MaxInputTokens:N0} · خرج {est.MinOutputTokens:N0}–{est.MaxOutputTokens:N0})"
            : $"تقدير التوكنز: ~{est.MaxTotalTokens:N0} (دخل {est.MaxInputTokens:N0} · خرج {est.MaxOutputTokens:N0})";

        if (est.IsAllLocalFree)
        {
            CostEstimateHeadline.Text = "$0.00 (محلي)";
            CostEstimateHeadline.SetResourceReference(TextBlock.ForegroundProperty, "SuccessFg");
        }
        else if (est.HasUnknownPrice && est.MaxCostUsd <= 0)
        {
            CostEstimateHeadline.Text = "حدّد السعر";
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
            string modelSummary = $"{r.Provider} · {(string.IsNullOrWhiteSpace(r.Model) ? "(بدون نموذج)" : r.Model)}";
            long minTok = r.MinInputTokens + r.MinOutputTokens;
            long maxTok = r.MaxInputTokens + r.MaxOutputTokens;
            string callsTok = r.MinCalls == r.MaxCalls
                ? $"{r.MaxCalls:N0} طلب · {maxTok:N0} توكن"
                : $"{r.MinCalls:N0}–{r.MaxCalls:N0} طلب · {minTok:N0}–{maxTok:N0} توكن";
            string costText = r.IsLocalFree
                ? "محلي · $0.00"
                : !r.HasPrice
                    ? "غير مسعّر"
                    : r.MaxCostUsd - r.MinCostUsd >= 0.0001
                        ? $"~{FormatUsd(r.MinCostUsd)}–{FormatUsd(r.MaxCostUsd)}"
                        : $"~{FormatUsd(r.MaxCostUsd)}";
            Brush costBrush = r.IsLocalFree
                ? ResBrush("SuccessFg")
                : !r.HasPrice
                    ? ResBrush("WarningFg")
                    : ResBrush("TextPrimary");

            roleItems.Add(new PreRunRoleDisplayItem(r.RoleLabel, modelSummary, callsTok, costText, costBrush));
        }
        CostEstimateRolesList.ItemsSource = roleItems;

        var notes = new List<string>();
        if (est.IsAllLocalFree)
            notes.Add("خادم محلي على localhost — مجاني بالكامل (التقدير لعدد التوكنز فقط).");
        else if (est.HasUnknownPrice && est.UnknownPriceModels.Count > 0)
            notes.Add($"نماذج بلا تسعير محلي: {string.Join("، ", est.UnknownPriceModels)} — أضف سعرها من «الاستهلاك والتكلفة».");
        if (est.IsRange)
            notes.Add("النطاق يعكس تدقيق الحوارات والشخصيات في الوضع الذكي مع تخطّي القوائم السليمة.");
        if (est.AnthropicCacheSavedUsd >= 0.0001)
            notes.Add($"يتضمّن خصم التخزين المؤقت لتعليمات النظام في Anthropic (~{FormatUsd(est.AnthropicCacheSavedUsd)}).");
        notes.Add("تقدير محلي تقريبي دون أي إرسال خارجي؛ قد تختلف الأرقام الفعلية تبعاً لطول الردود أو إعادة المحاولات.");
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
            CostEstimateTmText.Text = $"توفير الذاكرة المشتركة: -{est.SharedTmMatchedUnits:N0} نص{usdPart}";
        }

        bool showCache = est.AnthropicCacheSavedUsd >= 0.0001;
        if (showCache)
            CostEstimateCacheText.Text = $"خصم كاش Anthropic: -{FormatUsd(est.AnthropicCacheSavedUsd)}";

        CostEstimateTmPill.Visibility = showTm ? Visibility.Visible : Visibility.Collapsed;
        CostEstimateCachePill.Visibility = showCache ? Visibility.Visible : Visibility.Collapsed;
        CostEstimateSavingsPanel.Visibility = (showTm || showCache) ? Visibility.Visible : Visibility.Collapsed;
    }
}
