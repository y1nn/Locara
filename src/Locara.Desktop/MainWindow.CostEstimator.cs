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
        var input = new ProviderConnectionInput(
            Selected(Provider),
            Model?.Text ?? "",
            "",
            ApiUrl?.Text,
            Region?.Text ?? "",
            CertificateSha256?.Text ?? "",
            JsonMode?.IsChecked == true,
            RequestTimeoutInput?.Text);
        return ProviderProfileStore.TryBuildEstimateOptions(
            input,
            UnlimitedBudget?.IsChecked == true,
            CharacterBudget?.Text,
            RequestBudget?.Text,
            SelectedBatchSize());
    }

    private Dictionary<string, ProviderOptions> BuildProviderProfilesForEstimate(ProviderOptions primary) =>
        ProviderProfileStore.BuildOptionsMap(savedProfiles, activeProfileId, primary);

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
        var view = CostAndQaFormatting.BuildPreRunCostPresentation(est, English);
        if (view.IsEmptyScope)
        {
            ResetPreRunCostEstimateUi(view.Headline, view.TokensText, view.ScopeBadge);
            return;
        }

        CostEstimateScopeBadge.Text = view.ScopeBadge;
        CostEstimateHeadline.Text = view.Headline;
        CostEstimateHeadline.SetResourceReference(TextBlock.ForegroundProperty, view.HeadlineBrushKey);
        CostEstimateTokensText.Text = view.TokensText;
        ApplySavingsPills(view.Savings);
        CostEstimateSetPriceBtn.Visibility = view.ShowSetPriceButton ? Visibility.Visible : Visibility.Collapsed;
        CostEstimateRolesList.ItemsSource = view.IsAllSharedTm
            ? null
            : view.Roles.Select(r => new PreRunRoleDisplayItem(
                r.RoleLabel,
                r.ModelSummary,
                r.CallsAndTokensSummary,
                r.CostSummary,
                ResBrush(r.CostBrushKey))).ToList();
        CostEstimateFooterNote.Text = view.FooterNote;
    }

    private void ApplySavingsPills(PreRunSavingsPresentation savings)
    {
        if (savings.ShowTm) CostEstimateTmText.Text = savings.TmText;
        if (savings.ShowCache) CostEstimateCacheText.Text = savings.CacheText;

        CostEstimateTmPill.Visibility = savings.ShowTm ? Visibility.Visible : Visibility.Collapsed;
        CostEstimateCachePill.Visibility = savings.ShowCache ? Visibility.Visible : Visibility.Collapsed;
        CostEstimateSavingsPanel.Visibility = savings.ShowPanel ? Visibility.Visible : Visibility.Collapsed;
    }
}
