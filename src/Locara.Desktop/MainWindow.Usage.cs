using System.IO;
using System.Windows;
using System.Windows.Controls;
using Locara.Core;

namespace Locara.Desktop;

public partial class MainWindow
{
    private static string ModelPricingPath => UsagePricingLogic.PricingPath(UserData);
    private Dictionary<string, ModelPrice> customModelPrices = new(StringComparer.OrdinalIgnoreCase);
    private List<ModelUsageEntry> lastProjectUsage = [];

    private void LoadCustomPricing() =>
        customModelPrices = UsagePricingLogic.LoadCustomPricing(ModelPricingPath);

    private void SaveCustomPricing()
    {
        try
        {
            UsagePricingLogic.SaveCustomPricing(ModelPricingPath, customModelPrices);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Notify(StudioStrings.L("تعذّر حفظ جدول الأسعار. ", "Cannot save prices. ") + StudioStrings.Error(error), NoticeKind.Error);
        }
    }

    private (ModelPrice? Price, bool IsCustom) ResolveModelPrice(string model) =>
        UsagePricingLogic.ResolveModelPrice(model, customModelPrices);

    private static string FormatUsd(double amount) => UsagePricingLogic.FormatUsd(amount);

    private (double Cost, long Requests, long Tokens, int UnknownPriceModels) ComputeBaselineUsageSummary()
    {
        var summary = UsagePricingLogic.ComputeBaselineSummary(lastProjectUsage, customModelPrices);
        return (summary.Cost, summary.Requests, summary.Tokens, summary.UnknownPriceModels);
    }

    private void ApplyProjectUsage(IReadOnlyList<ModelUsageEntry> entries)
    {
        lastProjectUsage = entries.ToList();
        var view = UsagePricingLogic.BuildPresentation(entries, customModelPrices, StudioStrings.English);

        OverviewTotalTokens.Text = view.TotalTokensText;
        OverviewTokensBreakdown.Text = view.BreakdownText;
        OverviewTotalCost.Text = view.CostDisplay;
        OverviewTotalRequests.Text = view.OverviewRequestsText;

        UsageSummaryTokens.Text = view.TotalTokensText;
        UsageSummaryBreakdown.Text = view.BreakdownText;
        UsageSummaryCost.Text = view.CostDisplay;
        UsageSummaryCostHint.Text = view.CostHint;
        UsageSummaryRequests.Text = view.UsageRequestsText;
        UsageLedgerGrid.ItemsSource = view.Rows;

        if (string.IsNullOrWhiteSpace(PriceModelInput.Text) && view.Rows.Count > 0)
            PopulatePriceEditor(view.Rows[0]);
    }

    private void PopulatePriceEditor(UsageDisplayRow row)
    {
        PriceModelInput.Text = row.Model;
        PriceInputPerMillion.Text = UsagePricingLogic.FormatEditablePrice(row.InputPriceValue);
        PriceOutputPerMillion.Text = UsagePricingLogic.FormatEditablePrice(row.OutputPriceValue);
    }

    private void SelectUsageRow(object sender, SelectionChangedEventArgs e)
    {
        if (UsageLedgerGrid.SelectedItem is UsageDisplayRow row)
            PopulatePriceEditor(row);
    }

    private void OpenUsagePanel(object sender, RoutedEventArgs e) => OpenUsageSettings();

    private void OpenUsagePanel(object sender, System.Windows.Input.MouseButtonEventArgs e) => OpenUsageSettings();

    private void SaveModelPrice(object sender, RoutedEventArgs e)
    {
        string model = (PriceModelInput.Text ?? "").Trim();
        if (model.Length == 0)
        {
            Notify(StudioStrings.L("اختر نموذجاً من الجدول أو اكتب اسمه أولاً.", "Select a model or enter its name."), NoticeKind.Warning);
            return;
        }
        if (!UsagePricingLogic.TryParseUsd(PriceInputPerMillion.Text, out double inPrice)
            || !UsagePricingLogic.TryParseUsd(PriceOutputPerMillion.Text, out double outPrice))
        {
            Notify(StudioStrings.L("أدخل سعراً رقمياً صالحاً (مثال: 0.30 للدخل و 2.50 للخرج لكل مليون توكن).", "Enter numeric prices per million tokens, e.g. 0.30 input and 2.50 output."), NoticeKind.Warning);
            return;
        }
        customModelPrices[model] = new ModelPrice(inPrice, outPrice);
        SaveCustomPricing();
        ApplyProjectUsage(lastProjectUsage);
        SchedulePreRunCostEstimate();
        Notify((StudioStrings.English ? $"Saved {model} pricing (${inPrice:0.##} input / ${outPrice:0.##} output per million tokens)." : $"حُفظ سعر النموذج «{model}» (${inPrice:0.##} دخل / ${outPrice:0.##} خرج لكل 1M توكن)."), NoticeKind.Success);
    }

    private void ResetModelPrice(object sender, RoutedEventArgs e)
    {
        string model = (PriceModelInput.Text ?? "").Trim();
        if (model.Length == 0) return;
        customModelPrices.Remove(model);
        SaveCustomPricing();
        ApplyProjectUsage(lastProjectUsage);
        SchedulePreRunCostEstimate();
        var (suggested, _) = ResolveModelPrice(model);
        PriceInputPerMillion.Text = UsagePricingLogic.FormatEditablePrice(suggested?.InputPerMillion);
        PriceOutputPerMillion.Text = UsagePricingLogic.FormatEditablePrice(suggested?.OutputPerMillion);
        Notify(suggested != null
            ? (StudioStrings.English ? $"Restored default price for {model}." : $"أُعيد السعر الافتراضي للنموذج «{model}».")
            : (StudioStrings.English ? $"Removed custom price for {model}." : $"أُزيل السعر المخصّص للنموذج «{model}»."));
    }
}
