using System.IO;
using System.Text;
using System.Text.Json;
using Locara.Core;

namespace Locara.Desktop;

internal sealed record ProviderSettings(string Provider, string Model, string? BaseUrl, string Region,
    int MaxCharacters, int MaxRequests, string? CertificateSha256 = null, bool JsonMode = false, int TimeoutSeconds = 0);

internal sealed record ProviderProfilesFile(string ActiveProfileId, int MaxCharacters, int MaxRequests,
    List<SavedProviderProfile> Profiles, bool UnlimitedBudget = true);

internal sealed record ProviderBudget(int Characters, int Requests, bool Unlimited);

internal sealed record LoadedProviderState(
    List<SavedProviderProfile> Profiles,
    string ActiveProfileId,
    ProviderBudget Budget,
    bool HasLoadedBudget);

internal sealed record ProviderConnectionInput(
    string Provider,
    string Model,
    string ApiKey,
    string? BaseUrl,
    string Region,
    string CertificateSha256,
    bool JsonMode,
    string? TimeoutText);

internal static class ProviderProfileStore
{
    internal static ProviderBudget DefaultBudget { get; } = new(500000, 500, true);

    internal static SavedProviderProfile DefaultProfile() =>
        new("default", "الافتراضي", "openai-compatible", "", null, "");

    internal static string LegacySettingsPath(string userDataDir) =>
        Path.Combine(userDataDir, "provider.json");

    internal static string ProfilesPath(string userDataDir) =>
        Path.Combine(userDataDir, "provider-profiles.json");

    internal static string CertificatePath(string userDataDir, Uri address) =>
        Path.Combine(userDataDir, "server-certificates",
            Identity.Hash(Encoding.UTF8.GetBytes(address.GetLeftPart(UriPartial.Authority))) + ".sha256");

    internal static void WriteAtomic(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string staging = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(staging, content);
            File.Move(staging, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(staging)) File.Delete(staging);
        }
    }

    internal static LoadedProviderState Load(string userDataDir)
    {
        ProviderProfilesFile? loaded = null;
        string profilesPath = ProfilesPath(userDataDir);
        string legacyPath = LegacySettingsPath(userDataDir);
        if (File.Exists(profilesPath))
        {
            loaded = JsonSerializer.Deserialize<ProviderProfilesFile>(File.ReadAllText(profilesPath));
        }
        else if (File.Exists(legacyPath))
        {
            var legacy = JsonSerializer.Deserialize<ProviderSettings>(File.ReadAllText(legacyPath));
            if (legacy != null)
            {
                loaded = new ProviderProfilesFile("default", legacy.MaxCharacters, legacy.MaxRequests,
                [
                    new SavedProviderProfile("default", "الافتراضي", legacy.Provider, legacy.Model,
                        legacy.BaseUrl, legacy.Region, legacy.CertificateSha256, legacy.JsonMode)
                ]);
            }
        }

        if (loaded is { Profiles.Count: > 0 })
        {
            string activeId = loaded.Profiles.Any(p => p.Id == loaded.ActiveProfileId)
                ? loaded.ActiveProfileId
                : loaded.Profiles[0].Id;
            int characters = loaded.MaxCharacters > 0 ? loaded.MaxCharacters : DefaultBudget.Characters;
            int requests = loaded.MaxRequests > 0 ? loaded.MaxRequests : DefaultBudget.Requests;
            return new LoadedProviderState(
                loaded.Profiles,
                activeId,
                new ProviderBudget(characters, requests, loaded.UnlimitedBudget),
                HasLoadedBudget: true);
        }

        return new LoadedProviderState([DefaultProfile()], "default", DefaultBudget, HasLoadedBudget: false);
    }

    internal static bool TryUpdateBudget(
        ProviderBudget current,
        bool saveBudget,
        bool unlimitedChecked,
        string? charactersText,
        string? requestsText,
        out ProviderBudget updated)
    {
        updated = current;
        if (!saveBudget) return true;

        bool unlimited = unlimitedChecked;
        int characters = current.Characters;
        int requests = current.Requests;
        if (int.TryParse(charactersText, out int c) && c > 0 &&
            int.TryParse(requestsText, out int r) && r > 0)
        {
            characters = c;
            requests = r;
        }
        else if (!unlimited)
        {
            return false;
        }

        updated = new ProviderBudget(characters, requests, unlimited);
        return true;
    }

    internal static void Save(string userDataDir, string activeProfileId, ProviderBudget budget, List<SavedProviderProfile> profiles)
    {
        var file = new ProviderProfilesFile(activeProfileId, budget.Characters, budget.Requests, profiles, budget.Unlimited);
        WriteAtomic(ProfilesPath(userDataDir), JsonSerializer.Serialize(file));
    }

    internal static void SaveLegacySettings(string userDataDir, ProviderOptions options, ProviderBudget budget)
    {
        var settings = new ProviderSettings(
            options.Provider,
            options.Model,
            options.BaseUrl,
            options.Region ?? "",
            budget.Characters,
            budget.Requests,
            options.CertificateSha256,
            options.JsonMode,
            options.TimeoutSeconds);
        WriteAtomic(LegacySettingsPath(userDataDir), JsonSerializer.Serialize(settings));
    }

    internal static string NextUniqueProfileName(IReadOnlyList<SavedProviderProfile> existing, bool english)
    {
        int n = existing.Count + 1;
        string name = english ? $"Connection {n}" : $"اتصال {n}";
        while (existing.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            name = english ? $"Connection {++n}" : $"اتصال {++n}";
        return name;
    }

    internal static Dictionary<string, ProviderOptions> BuildOptionsMap(
        IReadOnlyList<SavedProviderProfile> profiles,
        string activeProfileId,
        ProviderOptions primary,
        Func<ProviderOptions, string, string>? readSavedKey = null)
    {
        var map = new Dictionary<string, ProviderOptions>(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in profiles)
        {
            if (profile.Id == activeProfileId)
            {
                map[profile.Name] = primary;
                continue;
            }
            var raw = new ProviderOptions(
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
            string key = "";
            if (readSavedKey != null && profile.RememberKey != false)
            {
                try { key = readSavedKey(raw, profile.Id); } catch { }
            }
            map[profile.Name] = key.Length > 0 ? raw with { ApiKey = key } : raw;
        }
        return map;
    }

    internal static IReadOnlyList<string> GetModelsForProfile(
        IReadOnlyList<SavedProviderProfile> profiles,
        string activeProfileId,
        string? activeModelText,
        string? profileName)
    {
        SavedProviderProfile? profile = string.IsNullOrWhiteSpace(profileName)
            ? profiles.FirstOrDefault(p => p.Id == activeProfileId) ?? (profiles.Count > 0 ? profiles[0] : null)
            : profiles.FirstOrDefault(p => p.Name.Equals(profileName.Trim(), StringComparison.OrdinalIgnoreCase));
        var models = new List<string>();
        if (profile == null) return models;
        if (profile.Id == activeProfileId && !string.IsNullOrWhiteSpace(activeModelText))
            models.Add(activeModelText.Trim());
        else if (!string.IsNullOrWhiteSpace(profile.Model))
            models.Add(profile.Model.Trim());
        if (profile.CachedModels != null)
        {
            foreach (string m in profile.CachedModels)
                if (!string.IsNullOrWhiteSpace(m) && !models.Contains(m, StringComparer.OrdinalIgnoreCase))
                    models.Add(m);
        }
        return models;
    }

    internal static int ParseClampedTimeoutOrZero(string? timeoutText)
    {
        if (int.TryParse((timeoutText ?? "").Trim(), out int parsed) && parsed > 0)
            return Math.Clamp(parsed, ApiProvider.MinTimeoutSeconds, ApiProvider.MaxTimeoutSeconds);
        return 0;
    }

    internal static ProviderOptions BuildConnectionOptions(
        ProviderConnectionInput input,
        SavedProviderProfile activeProfile,
        bool useSavedKey = true,
        bool allowIncomplete = false,
        Func<ProviderOptions, string, string>? readSavedKey = null)
    {
        int timeoutSeconds = ParseClampedTimeoutOrZero(input.TimeoutText);
        var options = new ProviderOptions(
            input.Provider,
            (input.Model ?? "").Trim(),
            input.ApiKey ?? "",
            string.IsNullOrWhiteSpace(input.BaseUrl) ? null : input.BaseUrl.Trim(),
            (input.Region ?? "").Trim(),
            CertificateSha256: (input.CertificateSha256 ?? "").Trim(),
            JsonMode: input.JsonMode,
            TimeoutSeconds: timeoutSeconds);
        if (allowIncomplete && (options.Provider == "azure" || (options.Provider == "openai-compatible" && string.IsNullOrWhiteSpace(options.BaseUrl))))
            return options;
        ApiProvider.ResolveBaseAddress(options);
        return useSavedKey && options.ApiKey.Length == 0 && activeProfile.RememberKey != false && readSavedKey != null
            ? options with { ApiKey = readSavedKey(options, activeProfile.Id) }
            : options;
    }

    internal static ProviderOptions BuildProviderOptions(
        ProviderOptions connection,
        string? timeoutText,
        bool unlimitedBudget,
        string? characterBudgetText,
        string? requestBudgetText,
        int batchSize,
        bool team = false)
    {
        if (!team) ProviderReadiness.RequireKey(connection);
        if (!int.TryParse(timeoutText, out int timeout) || timeout < ApiProvider.MinTimeoutSeconds || timeout > ApiProvider.MaxTimeoutSeconds)
            throw new ArgumentException(StudioStrings.English
                ? $"Enter a request timeout in seconds ({ApiProvider.MinTimeoutSeconds}–{ApiProvider.MaxTimeoutSeconds})."
                : $"أدخل مهلة طلب صالحة بالثواني ({ApiProvider.MinTimeoutSeconds}–{ApiProvider.MaxTimeoutSeconds}).");

        int maxCharacters = int.MaxValue;
        int maxRequests = int.MaxValue;
        if (!unlimitedBudget)
        {
            if (!int.TryParse(characterBudgetText, out maxCharacters) || maxCharacters <= 0
                || !int.TryParse(requestBudgetText, out maxRequests) || maxRequests <= 0)
                throw new SetupException(SetupPage.Budget, StudioStrings.L(
                    "أدخل حدّاً موجباً للأحرف والطلبات أو فعّل خيار «بلا سقف».",
                    "Enter positive character and request limits or enable unlimited use."));
        }

        var options = connection with
        {
            BatchSize = batchSize,
            MaxCharacters = maxCharacters,
            MaxRequests = maxRequests
        };
        if (!team) ApiProvider.ResolveEndpoint(options);
        return options;
    }

    internal static ProviderOptions? TryBuildEstimateOptions(
        ProviderConnectionInput input,
        bool unlimitedBudget,
        string? characterBudgetText,
        string? requestBudgetText,
        int batchSize)
    {
        int timeoutSeconds = ParseClampedTimeoutOrZero(input.TimeoutText);
        int requests = int.MaxValue;
        int characters = int.MaxValue;
        if (!unlimitedBudget &&
            (!int.TryParse(requestBudgetText, out requests) || requests <= 0 ||
             !int.TryParse(characterBudgetText, out characters) || characters <= 0))
            return null;

        var options = new ProviderOptions(
            MaxRequests: requests,
            MaxCharacters: characters,
            Provider: input.Provider,
            Model: (input.Model ?? "").Trim(),
            ApiKey: "",
            BaseUrl: string.IsNullOrWhiteSpace(input.BaseUrl) ? null : input.BaseUrl.Trim(),
            Region: (input.Region ?? "").Trim(),
            BatchSize: batchSize,
            CertificateSha256: (input.CertificateSha256 ?? "").Trim(),
            JsonMode: input.JsonMode,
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

    internal static string ReadSavedCertificate(string userDataDir, string provider, string? apiUrlText)
    {
        if (provider != "openai-compatible"
            || !Uri.TryCreate((apiUrlText ?? "").Trim(), UriKind.Absolute, out var address)
            || address.Scheme != Uri.UriSchemeHttps)
            return "";
        string path = CertificatePath(userDataDir, address);
        return File.Exists(path) ? File.ReadAllText(path).Trim() : "";
    }

    internal static void SaveCertificate(string userDataDir, Uri address, string? fingerprint)
    {
        string path = CertificatePath(userDataDir, address);
        if (string.IsNullOrWhiteSpace(fingerprint))
        {
            if (File.Exists(path)) File.Delete(path);
            return;
        }
        WriteAtomic(path, fingerprint);
    }
}
