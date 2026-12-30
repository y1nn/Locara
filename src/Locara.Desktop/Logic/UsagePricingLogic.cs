using System.Globalization;
using System.IO;
using System.Text.Json;
using Locara.Core;

namespace Locara.Desktop;

internal sealed record UsageDisplayRow(
    string Model,
    string Provider,
    string RequestsText,
    string InputText,
    string OutputText,
    string ThinkingText,
    string TotalText,
    string InputPriceText,
    string OutputPriceText,
    string CostText,
    double? InputPriceValue,
    double? OutputPriceValue);

internal sealed record UsageBaselineSummary(
    double Cost,
    long Requests,
    long Tokens,
    int UnknownPriceModels);

internal sealed record UsagePresentation(
    IReadOnlyList<UsageDisplayRow> Rows,
    string TotalTokensText,
    string BreakdownText,
    string CostDisplay,
    string CostHint,
    string OverviewRequestsText,
    string UsageRequestsText);

internal static class UsagePricingLogic
{
    internal static string PricingPath(string userDataDir) =>
        Path.Combine(userDataDir, "model-pricing.json");

    internal static Dictionary<string, ModelPrice> LoadCustomPricing(string path)
    {
        var prices = new Dictionary<string, ModelPrice>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path)) return prices;
        try
        {
            var loaded = JsonSerializer.Deserialize<Dictionary<string, ModelPrice>>(File.ReadAllText(path));
            if (loaded == null) return prices;
            foreach (var entry in loaded)
            {
                if (!string.IsNullOrWhiteSpace(entry.Key) && entry.Value != null)
                    prices[entry.Key.Trim()] = entry.Value;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        return prices;
    }

    internal static void SaveCustomPricing(string path, IReadOnlyDictionary<string, ModelPrice> customPrices) =>
        ProviderProfileStore.WriteAtomic(path, JsonSerializer.Serialize(customPrices));

    internal static (ModelPrice? Price, bool IsCustom) ResolveModelPrice(
        string? model,
        IReadOnlyDictionary<string, ModelPrice> customPrices)
    {
        string key = (model ?? "").Trim();
        if (key.Length > 0 && customPrices.TryGetValue(key, out var custom))
            return (custom, true);
        return (ModelPricing.Suggest(key), false);
    }

    internal static string FormatUsd(double amount) =>
        amount <= 0 ? "$0.00" : amount < 0.01 ? $"${amount:0.0000}" : $"${amount:0.00}";

    internal static bool TryParseUsd(string? text, out double value)
    {
        string normalized = (text ?? "").Trim().Replace("$", "").Replace(",", ".");
        return double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && value >= 0;
    }

    internal static string FormatEditablePrice(double? value) =>
        value?.ToString("0.####", CultureInfo.InvariantCulture) ?? "";

    internal static UsageBaselineSummary ComputeBaselineSummary(
        IReadOnlyList<ModelUsageEntry> entries,
        IReadOnlyDictionary<string, ModelPrice> customPrices)
    {
        double totalCost = 0;
        long totalReqs = 0, totalTokens = 0;
        int unknownPriceModels = 0;
        foreach (var entry in entries)
        {
            totalReqs += entry.Requests;
            totalTokens += entry.TotalTokens;
            var (price, _) = ResolveModelPrice(entry.Model, customPrices);
            if (entry.Requests > 0 && entry.TotalTokens == 0) unknownPriceModels++;
            else if (price != null)
                totalCost += ModelPricing.CalculateCost(entry, price);
            else if (entry.TotalTokens > 0)
                unknownPriceModels++;
        }
        return new UsageBaselineSummary(totalCost, totalReqs, totalTokens, unknownPriceModels);
    }

    internal static UsagePresentation BuildPresentation(
        IReadOnlyList<ModelUsageEntry> entries,
        IReadOnlyDictionary<string, ModelPrice> customPrices,
        bool english)
    {
        long totalReqs = 0, totalIn = 0, totalOut = 0, totalThink = 0, totalTokens = 0;
        double totalCost = 0;
        int unknownPriceModels = 0;
        var rows = new List<UsageDisplayRow>(entries.Count);

        foreach (var entry in entries)
        {
            totalReqs += entry.Requests;
            totalIn += entry.InputTokens;
            totalOut += entry.OutputTokens;
            totalThink += entry.ThinkingTokens;
            totalTokens += entry.TotalTokens;

            var (price, isCustom) = ResolveModelPrice(entry.Model, customPrices);
            string inPriceText = english ? "Unspecified" : "غير محدد";
            string outPriceText = english ? "Unspecified" : "غير محدد";
            string costText = "—";
            if (entry.Requests > 0 && entry.TotalTokens == 0)
            {
                unknownPriceModels++;
                costText = english ? "Unknown" : "غير معروفة";
            }
            else if (price != null)
            {
                double cost = ModelPricing.CalculateCost(entry, price);
                totalCost += cost;
                string suffix = isCustom ? " ★" : "";
                inPriceText = $"${price.InputPerMillion:0.##}{suffix}";
                outPriceText = $"${price.OutputPerMillion:0.##}{suffix}";
                costText = FormatUsd(cost);
            }
            else if (entry.TotalTokens > 0)
            {
                unknownPriceModels++;
            }

            rows.Add(new UsageDisplayRow(
                Model: entry.Model,
                Provider: entry.Provider,
                RequestsText: entry.Requests.ToString("N0"),
                InputText: entry.InputTokens.ToString("N0"),
                OutputText: entry.OutputTokens.ToString("N0"),
                ThinkingText: entry.ThinkingTokens.ToString("N0"),
                TotalText: entry.TotalTokens.ToString("N0"),
                InputPriceText: inPriceText,
                OutputPriceText: outPriceText,
                CostText: costText,
                InputPriceValue: price?.InputPerMillion,
                OutputPriceValue: price?.OutputPerMillion));
        }

        string breakdown = totalThink > 0
            ? (english ? $"Input {totalIn:N0} · Output {totalOut:N0} · Reasoning {totalThink:N0}" : $"دخل: {totalIn:N0} · خرج: {totalOut:N0} · تفكير: {totalThink:N0}")
            : (english ? $"Input {totalIn:N0} · Output {totalOut:N0}" : $"دخل: {totalIn:N0} · خرج: {totalOut:N0}");
        string costDisplay = totalTokens == 0 && totalReqs > 0 ? (english ? "Unknown" : "غير معروفة")
            : totalTokens == 0 ? "$0.00"
            : unknownPriceModels > 0 && totalCost == 0 ? (english ? "Set price" : "حدد السعر")
            : unknownPriceModels > 0 ? $"{FormatUsd(totalCost)}+" : FormatUsd(totalCost);
        string costHint = unknownPriceModels > 0
            ? (english ? $"{unknownPriceModels} models have no price. Select a model in the table to set its price." : $"يوجد {unknownPriceModels} نموذج بلا سعر — حدّده من الجدول")
            : (english ? "Estimate based on editable model prices" : "تقديري حسب أسعار كل نموذج (قابل للتعديل)");
        string overviewRequests = totalReqs > 0
            ? (english ? $"{totalReqs:N0} requests across {entries.Count} models" : $"{totalReqs:N0} طلب عبر {entries.Count} نموذج")
            : (english ? "0 requests logged" : "0 طلب مسجّل");
        string usageRequests = english ? $"{totalReqs:N0} requests" : $"{totalReqs:N0} طلب";

        return new UsagePresentation(
            rows,
            totalTokens.ToString("N0"),
            breakdown,
            costDisplay,
            costHint,
            overviewRequests,
            usageRequests);
    }
}
