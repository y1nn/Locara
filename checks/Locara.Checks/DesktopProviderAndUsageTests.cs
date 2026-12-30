using System.Text.Json;
using Locara.Core;
using Locara.Desktop;
using Xunit;

namespace Locara.Checks;

public sealed class DesktopProviderAndUsageTests
{
    [Fact]
    public void ProviderProfileStoreLoadsDefaultMigratesLegacyAndRoundTripsAtomically()
    {
        using var ws = new TempWorkspace();
        string dataDir = ws.PathOf("userdata");

        var fresh = ProviderProfileStore.Load(dataDir);
        Assert.False(fresh.HasLoadedBudget);
        Assert.Equal("default", fresh.ActiveProfileId);
        Assert.Single(fresh.Profiles);
        Assert.Equal("الافتراضي", fresh.Profiles[0].Name);

        var legacy = new ProviderSettings("openai-compatible", "gpt-4o-mini", "http://127.0.0.1:11434/v1", "eastus",
            MaxCharacters: 0, MaxRequests: -5, CertificateSha256: "ABC", JsonMode: true);
        ProviderProfileStore.WriteAtomic(ProviderProfileStore.LegacySettingsPath(dataDir), JsonSerializer.Serialize(legacy));

        var migrated = ProviderProfileStore.Load(dataDir);
        Assert.True(migrated.HasLoadedBudget);
        Assert.Equal("default", migrated.ActiveProfileId);
        Assert.Equal(500000, migrated.Budget.Characters);
        Assert.Equal(500, migrated.Budget.Requests);
        Assert.True(migrated.Budget.Unlimited);
        Assert.Equal("gpt-4o-mini", migrated.Profiles[0].Model);
        Assert.True(migrated.Profiles[0].JsonMode);

        var second = new SavedProviderProfile("p2", "Ollama (محلي)", "openai-compatible", "llama3",
            "http://127.0.0.1:11434/v1", "", CachedModels: ["llama3", "qwen2.5"], TimeoutSeconds: 180, RememberKey: false);
        var profiles = new List<SavedProviderProfile> { migrated.Profiles[0], second };
        ProviderProfileStore.Save(dataDir, "missing-id", new ProviderBudget(120000, 40, false), profiles);

        var reloaded = ProviderProfileStore.Load(dataDir);
        Assert.Equal("default", reloaded.ActiveProfileId); // Falls back to first profile when saved ID is missing.
        Assert.Equal(120000, reloaded.Budget.Characters);
        Assert.Equal(40, reloaded.Budget.Requests);
        Assert.False(reloaded.Budget.Unlimited);
        Assert.Equal(2, reloaded.Profiles.Count);
        Assert.Equal("Ollama (local)", SavedProviderProfile.FormatDisplayName(reloaded.Profiles[1].Name, english: true));
    }

    [Fact]
    public void ProviderProfileStoreBudgetNamesOptionsMapModelsAndCertificatesBehaveAccurately()
    {
        var current = new ProviderBudget(500000, 500, true);
        Assert.True(ProviderProfileStore.TryUpdateBudget(current, saveBudget: false, false, "bad", "bad", out var unchanged));
        Assert.Equal(current, unchanged);

        Assert.False(ProviderProfileStore.TryUpdateBudget(current, saveBudget: true, unlimitedChecked: false, "0", "10", out _));
        Assert.True(ProviderProfileStore.TryUpdateBudget(current, saveBudget: true, unlimitedChecked: true, "bad", "bad", out var keptNums));
        Assert.Equal(new ProviderBudget(500000, 500, true), keptNums);
        Assert.True(ProviderProfileStore.TryUpdateBudget(current, saveBudget: true, unlimitedChecked: false, "250000", "75", out var customBudget));
        Assert.Equal(new ProviderBudget(250000, 75, false), customBudget);

        var p1 = new SavedProviderProfile("p1", "Connection 2", "openai", "gpt-4o", null, "", CachedModels: ["gpt-4o", "gpt-4o-mini", "GPT-4O"]);
        var p2 = new SavedProviderProfile("p2", "Local", "openai-compatible", "qwen", "http://127.0.0.1:8080/v1", "", RememberKey: false);
        var p3 = new SavedProviderProfile("p3", "Backup", "gemini", "gemini-2.5-flash", null, "", RememberKey: true);
        var all = new List<SavedProviderProfile> { p1, p2, p3 };

        Assert.Equal("Connection 4", ProviderProfileStore.NextUniqueProfileName(all, english: true));
        Assert.Equal("اتصال 4", ProviderProfileStore.NextUniqueProfileName(all, english: false));

        var primary = new ProviderOptions("openai", "gpt-4o", "primary-key", BatchSize: 12, MaxCharacters: 9000, MaxRequests: 20);
        var mapWithKeys = ProviderProfileStore.BuildOptionsMap(all, "p1", primary, (_, id) => id == "p3" ? "saved-p3" : throw new InvalidOperationException("vault"));
        Assert.Equal(primary, mapWithKeys["Connection 2"]);
        Assert.Equal("", mapWithKeys["Local"].ApiKey);
        Assert.Equal("saved-p3", mapWithKeys["Backup"].ApiKey);
        Assert.Equal(12, mapWithKeys["Backup"].BatchSize);

        var mapNoKeys = ProviderProfileStore.BuildOptionsMap(all, "p1", primary);
        Assert.Equal("", mapNoKeys["Backup"].ApiKey);

        var activeModels = ProviderProfileStore.GetModelsForProfile(all, "p1", "gpt-4.1", null);
        Assert.Equal(["gpt-4.1", "gpt-4o", "gpt-4o-mini"], activeModels);
        Assert.Equal(["qwen"], ProviderProfileStore.GetModelsForProfile(all, "p1", "gpt-4.1", "local"));
        Assert.Empty(ProviderProfileStore.GetModelsForProfile(all, "p1", "gpt-4.1", "unknown"));

        Assert.Equal(0, ProviderProfileStore.ParseClampedTimeoutOrZero(""));
        Assert.Equal(0, ProviderProfileStore.ParseClampedTimeoutOrZero("-10"));
        Assert.Equal(ApiProvider.MinTimeoutSeconds, ProviderProfileStore.ParseClampedTimeoutOrZero("1"));
        Assert.Equal(ApiProvider.MaxTimeoutSeconds, ProviderProfileStore.ParseClampedTimeoutOrZero("999999"));

        using var ws = new TempWorkspace();
        string dataDir = ws.PathOf("certs");
        var httpsUri = new Uri("https://127.0.0.1:8443/v1");
        ProviderProfileStore.SaveCertificate(dataDir, httpsUri, "DEADBEEF");
        Assert.Equal("DEADBEEF", ProviderProfileStore.ReadSavedCertificate(dataDir, "openai-compatible", "https://127.0.0.1:8443/v1/chat"));
        Assert.Equal("", ProviderProfileStore.ReadSavedCertificate(dataDir, "openai", "https://127.0.0.1:8443/v1"));
        Assert.Equal("", ProviderProfileStore.ReadSavedCertificate(dataDir, "openai-compatible", "http://127.0.0.1:8443/v1"));
        ProviderProfileStore.SaveCertificate(dataDir, httpsUri, "");
        Assert.Equal("", ProviderProfileStore.ReadSavedCertificate(dataDir, "openai-compatible", "https://127.0.0.1:8443/v1"));

        ProviderProfileStore.SaveLegacySettings(dataDir, primary, customBudget);
        Assert.True(File.Exists(ProviderProfileStore.LegacySettingsPath(dataDir)));
    }

    [Fact]
    public void ProviderProfileStoreConnectionProviderAndEstimateValidationMatchesGuardrails()
    {
        var active = new SavedProviderProfile("p1", "Default", "openai-compatible", "llama3", "http://127.0.0.1:11434/v1", "", RememberKey: true);
        var incomplete = new ProviderConnectionInput("openai-compatible", "", "", "", "", "", false, "90");
        var allowed = ProviderProfileStore.BuildConnectionOptions(incomplete, active, allowIncomplete: true);
        Assert.Null(allowed.BaseUrl);
        Assert.Throws<ArgumentException>(() => ProviderProfileStore.BuildConnectionOptions(incomplete, active, allowIncomplete: false));

        var localInput = new ProviderConnectionInput("openai-compatible", "llama3", "", "http://127.0.0.1:11434/v1", "", "", true, "120");
        var conn = ProviderProfileStore.BuildConnectionOptions(localInput, active, useSavedKey: true, readSavedKey: (_, _) => "vault-key");
        Assert.Equal("vault-key", conn.ApiKey);
        Assert.Equal(120, conn.TimeoutSeconds);

        var noKeyConn = ProviderProfileStore.BuildConnectionOptions(localInput, active with { RememberKey = false }, useSavedKey: true, readSavedKey: (_, _) => "vault-key");
        Assert.Equal("", noKeyConn.ApiKey);

        Assert.Throws<ArgumentException>(() => ProviderProfileStore.BuildProviderOptions(conn, "1", true, "", "", 10));
        var budgetEx = Assert.Throws<SetupException>(() => ProviderProfileStore.BuildProviderOptions(conn, "120", false, "0", "50", 10));
        Assert.Equal(SetupPage.Budget, budgetEx.Page);

        var full = ProviderProfileStore.BuildProviderOptions(conn, "120", true, "", "", 8);
        Assert.Equal(8, full.BatchSize);
        Assert.Equal(int.MaxValue, full.MaxCharacters);
        Assert.Equal(int.MaxValue, full.MaxRequests);

        Assert.Null(ProviderProfileStore.TryBuildEstimateOptions(localInput, unlimitedBudget: false, "0", "10", 8));
        Assert.Null(ProviderProfileStore.TryBuildEstimateOptions(incomplete, unlimitedBudget: true, "", "", 8));
        var est = ProviderProfileStore.TryBuildEstimateOptions(localInput, unlimitedBudget: false, "5000", "25", 8);
        Assert.NotNull(est);
        Assert.Equal("", est!.ApiKey);
        Assert.Equal(25, est.MaxRequests);
    }

    [Fact]
    public void UsagePricingLogicRoundTripsCustomPricesParsesUsdAndBuildsBilingualPresentations()
    {
        using var ws = new TempWorkspace();
        string path = UsagePricingLogic.PricingPath(ws.PathOf("pricing"));
        Assert.Empty(UsagePricingLogic.LoadCustomPricing(path));

        var custom = new Dictionary<string, ModelPrice>(StringComparer.OrdinalIgnoreCase)
        {
            ["my-custom-model"] = new ModelPrice(0.5, 1.5)
        };
        UsagePricingLogic.SaveCustomPricing(path, custom);
        var loaded = UsagePricingLogic.LoadCustomPricing(path);
        Assert.True(loaded.ContainsKey("MY-CUSTOM-MODEL"));

        File.WriteAllText(path, "{bad json");
        Assert.Empty(UsagePricingLogic.LoadCustomPricing(path));

        Assert.Equal("$0.00", UsagePricingLogic.FormatUsd(0));
        Assert.Equal("$0.0025", UsagePricingLogic.FormatUsd(0.0025));
        Assert.Equal("$1.25", UsagePricingLogic.FormatUsd(1.25));

        Assert.True(UsagePricingLogic.TryParseUsd(" $0,30 ", out double parsed));
        Assert.Equal(0.30, parsed, 4);
        Assert.False(UsagePricingLogic.TryParseUsd("-1", out _));
        Assert.False(UsagePricingLogic.TryParseUsd("abc", out _));
        Assert.Equal("0.3", UsagePricingLogic.FormatEditablePrice(0.3));
        Assert.Equal("", UsagePricingLogic.FormatEditablePrice(null));

        var entries = new List<ModelUsageEntry>
        {
            new(Provider: "openai-compatible", Model: "my-custom-model", Requests: 3, InputTokens: 1_000_000, OutputTokens: 500_000, ThinkingTokens: 100_000, TotalTokens: 1_600_000, Characters: 0),
            new(Provider: "openai-compatible", Model: "unknown-private-model", Requests: 2, InputTokens: 1000, OutputTokens: 500, ThinkingTokens: 0, TotalTokens: 1500, Characters: 0),
            new(Provider: "openai-compatible", Model: "zero-token-model", Requests: 1, InputTokens: 0, OutputTokens: 0, ThinkingTokens: 0, TotalTokens: 0, Characters: 420)
        };

        var baseline = UsagePricingLogic.ComputeBaselineSummary(entries, custom);
        Assert.Equal(6, baseline.Requests);
        Assert.Equal(1_601_500, baseline.Tokens);
        Assert.Equal(2, baseline.UnknownPriceModels);
        Assert.True(baseline.Cost > 1.2);

        var en = UsagePricingLogic.BuildPresentation(entries, custom, english: true);
        Assert.Equal(3, en.Rows.Count);
        Assert.EndsWith("★", en.Rows[0].InputPriceText, StringComparison.Ordinal);
        Assert.Equal("Unknown", en.Rows[2].CostText);
        Assert.Contains("Reasoning", en.BreakdownText, StringComparison.Ordinal);
        Assert.EndsWith("+", en.CostDisplay, StringComparison.Ordinal);
        Assert.Contains("2 models have no price", en.CostHint, StringComparison.Ordinal);
        Assert.Contains("6 requests across 3 models", en.OverviewRequestsText, StringComparison.Ordinal);
        Assert.DoesNotMatch("[ء-ي]", en.CostHint);

        var ar = UsagePricingLogic.BuildPresentation(entries, custom, english: false);
        Assert.Equal("غير معروفة", ar.Rows[2].CostText);
        Assert.Contains("تفكير:", ar.BreakdownText, StringComparison.Ordinal);
        Assert.Matches("[ء-ي]", ar.CostHint);

        var emptyEn = UsagePricingLogic.BuildPresentation([], custom, english: true);
        Assert.Equal("$0.00", emptyEn.CostDisplay);
        Assert.Equal("0 requests logged", emptyEn.OverviewRequestsText);
    }
}
