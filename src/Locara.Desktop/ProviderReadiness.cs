using Locara.Core;

namespace Locara.Desktop;

internal enum SetupPage { Connection, Routing, Budget }

internal sealed class SetupException(SetupPage page, string message) : Exception(message)
{
    internal SetupPage Page { get; } = page;
}

internal static class ProviderReadiness
{
    internal static void RequireKey(ProviderOptions options, string profile = "")
    {
        if (!LocalLlmPresets.IsLocalEndpoint(options) && string.IsNullOrWhiteSpace(options.ApiKey))
            throw new SetupException(profile.Length == 0 ? SetupPage.Connection : SetupPage.Routing,
                StudioStrings.L("أدخل مفتاح API للاتصال البعيد.", "Enter an API key for the remote connection.") + (profile.Length > 0 ? " " + profile : ""));
    }

    // A fully routed team uses a configured profile for its connection fingerprint.
    // Never substitute a route when an implicit role could send to the wrong server.
    internal static ProviderOptions TeamConnection(ProviderOptions primary, TeamSettings settings,
        IReadOnlyDictionary<string, ProviderOptions> profiles)
    {
        if (!string.IsNullOrWhiteSpace(primary.Model) && primary.Provider != "azure") return primary;
        if (string.IsNullOrWhiteSpace(settings.TranslatorProfile)
            || (!settings.FastMode && string.IsNullOrWhiteSpace(settings.ReviewerProfile))
            || (!settings.FastMode && !settings.ReviewDrafts && string.IsNullOrWhiteSpace(settings.SupervisorProfile))
            || !profiles.TryGetValue(settings.TranslatorProfile, out var translator)) return primary;
        return translator with
        {
            Model = string.IsNullOrWhiteSpace(settings.TranslatorModel) ? translator.Model : settings.TranslatorModel,
            BatchSize = primary.BatchSize,
            MaxRequests = primary.MaxRequests,
            MaxCharacters = primary.MaxCharacters
        };
    }

    internal static void CheckRoutes(ProviderOptions primary, TeamSettings settings,
        IReadOnlyDictionary<string, ProviderOptions> profiles, int workers, bool supervisor, bool loreOnly = false, bool structuralOnly = false,
        bool savedReviewer = false)
    {
        if (primary.Provider.Equals("azure", StringComparison.OrdinalIgnoreCase))
            throw new SetupException(SetupPage.Connection, StudioStrings.L("اختر مزوّداً يدعم تعليمات النظام لتشغيل الفريق.", "Choose a provider that supports system instructions for team runs."));
        ApiProvider.ResolveEndpoint(primary);
        try { TranslationTeam.ValidateConfiguration(primary, settings, profiles); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            throw new SetupException(SetupPage.Routing, StudioStrings.Error(ex));
        }

        if (structuralOnly) return;

        void Check(int worker, string role)
        {
            var route = TranslationTeam.ResolveAssignment(settings, primary, profiles, worker, role);
            RequireKey(route.Profile.Length == 0 ? primary : profiles[route.Profile], route.Profile);
        }

        if (supervisor) Check(0, "supervisor");
        if (loreOnly || workers == 0) return;
        for (int i = 1; i <= workers; i++)
        {
            if (!settings.ShortenLength) Check(i, "translator");
            if (!settings.FastMode || savedReviewer) Check(i, "reviewer");
        }
    }
}

internal sealed record SavedProviderProfile(string Id, string Name, string Provider, string Model, string? BaseUrl,
    string Region, string? CertificateSha256 = null, bool JsonMode = false, string[]? CachedModels = null, int TimeoutSeconds = 0, bool? RememberKey = null)
{
    public string DisplayName => FormatDisplayName(Name);

    internal static string FormatDisplayName(string name) => FormatDisplayName(name, StudioStrings.English);

    internal static string FormatDisplayName(string name, bool english) => !english ? name : name switch
    {
        "الافتراضي" => "Default",
        "Ollama (محلي)" => "Ollama (local)",
        "LM Studio (محلي)" => "LM Studio (local)",
        _ => name
    };
}

internal static class ProviderCredentialLifecycle
{
    internal static bool TryResolveOptions(string? provider, string? model, string? baseUrl, string? region, out ProviderOptions? options)
    {
        options = null;
        string normalizedProvider = (provider ?? "").Trim();
        string? normalizedUrl = string.IsNullOrWhiteSpace(baseUrl) ? null : baseUrl.Trim();
        if (normalizedProvider.Length == 0
            || (normalizedProvider.Equals("openai-compatible", StringComparison.OrdinalIgnoreCase) && normalizedUrl == null))
            return false;

        var candidate = new ProviderOptions(normalizedProvider, model ?? "", "", normalizedUrl, region ?? "");
        try
        {
            ApiProvider.ResolveBaseAddress(candidate);
            options = candidate;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or UriFormatException)
        {
            return false;
        }
    }

    internal static bool IsLegacyTargetShared(ProviderOptions options, string profileId, IReadOnlyList<SavedProviderProfile> allProfiles)
    {
        string targetLegacy = ProviderCredentialScope.LegacyTarget(options, "Locara");
        foreach (var other in allProfiles)
        {
            if (other.Id == profileId || other.RememberKey == false) continue;
            if (!string.Equals(other.Provider, options.Provider, StringComparison.Ordinal)) continue;
            if (!TryResolveOptions(other.Provider, other.Model, other.BaseUrl, other.Region, out var otherOptions)) continue;
            if (string.Equals(ProviderCredentialScope.LegacyTarget(otherOptions!, "Locara"), targetLegacy, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    internal static IReadOnlyList<string> PlanTargetsToDelete(ProviderOptions? edited, SavedProviderProfile saved,
        IReadOnlyList<SavedProviderProfile> allProfiles)
    {
        var planned = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void Collect(ProviderOptions candidate)
        {
            bool shared = IsLegacyTargetShared(candidate, saved.Id, allProfiles);
            foreach (string target in ProviderCredentialScope.TargetsToDelete(candidate, saved.Id, deleteLegacy: !shared))
            {
                if (seen.Add(target)) planned.Add(target);
            }
        }

        if (TryResolveOptions(saved.Provider, saved.Model, saved.BaseUrl, saved.Region, out var previous))
            Collect(previous!);
        if (edited != null && TryResolveOptions(edited.Provider, edited.Model, edited.BaseUrl, edited.Region, out var current))
            Collect(current!);

        return planned;
    }

    internal static void ForgetProfileKeys(ProviderOptions? edited, SavedProviderProfile saved,
        IReadOnlyList<SavedProviderProfile> allProfiles, Action<string> deleteTarget)
    {
        foreach (string target in PlanTargetsToDelete(edited, saved, allProfiles))
            deleteTarget(target);
    }

    internal static string ReadSavedKey(ProviderOptions options, SavedProviderProfile profile, Func<string, string> readTarget) =>
        profile.RememberKey == false ? "" : ProviderCredentialScope.Read(options, profile.Id, readTarget);

    internal static bool SaveProfile(
        List<SavedProviderProfile> profiles,
        string activeProfileId,
        SavedProviderProfile updated,
        ProviderOptions validatedOptions,
        string enteredApiKey,
        bool requestedKeepKey,
        Func<bool> persistProfiles,
        Action<ProviderOptions, string?> writeCredential,
        Action<string> deleteTarget,
        out bool effectiveKeepKey)
    {
        bool isLocal = LocalLlmPresets.IsLocalEndpoint(validatedOptions);
        bool shouldWrite = false;
        if (requestedKeepKey)
        {
            if (enteredApiKey.Length > 0)
            {
                if (enteredApiKey.Length > 1280)
                    throw new ArgumentException(StudioStrings.L("أدخل مفتاحاً صالحاً للحفظ في Windows.", "Enter a valid key to save in Windows."));
                effectiveKeepKey = true;
                shouldWrite = true;
            }
            else if (validatedOptions.ApiKey.Length > 0)
            {
                effectiveKeepKey = true;
            }
            else if (isLocal)
            {
                effectiveKeepKey = false;
            }
            else
            {
                throw new ArgumentException(StudioStrings.L("أدخل مفتاحاً صالحاً للحفظ في Windows.", "Enter a valid key to save in Windows."));
            }
        }
        else
        {
            effectiveKeepKey = false;
        }

        int idx = profiles.FindIndex(p => p.Id == activeProfileId);
        SavedProviderProfile? previous = idx >= 0 ? profiles[idx] : null;
        var finalProfile = updated with { RememberKey = effectiveKeepKey };

        void Rollback()
        {
            if (idx >= 0) profiles[idx] = previous!;
            else if (profiles.Count > 0 && profiles[^1].Id == finalProfile.Id) profiles.RemoveAt(profiles.Count - 1);
        }

        if (idx >= 0) profiles[idx] = finalProfile;
        else profiles.Add(finalProfile);

        // Persist profiles first so a disk/permission failure cannot leave Vault/memory diverged or resurrect a shared legacy key.
        if (!persistProfiles())
        {
            Rollback();
            return false;
        }

        try
        {
            if (shouldWrite)
                writeCredential(validatedOptions with { ApiKey = enteredApiKey }, activeProfileId);
            else if (!effectiveKeepKey)
                ForgetProfileKeys(validatedOptions, previous ?? finalProfile, profiles, deleteTarget);
        }
        catch
        {
            Rollback();
            try { persistProfiles(); } catch { }
            throw;
        }

        return true;
    }

    internal static bool ForgetActiveKey(
        List<SavedProviderProfile> profiles,
        string activeProfileId,
        ProviderOptions? editedRaw,
        Func<bool> persistProfiles,
        Action<string> deleteTarget)
    {
        int idx = profiles.FindIndex(p => p.Id == activeProfileId);
        if (idx < 0) return false;

        var previous = profiles[idx];
        profiles[idx] = previous with { RememberKey = false };

        if (!persistProfiles())
        {
            profiles[idx] = previous;
            return false;
        }

        try
        {
            ForgetProfileKeys(editedRaw, previous, profiles, deleteTarget);
        }
        catch
        {
            profiles[idx] = previous;
            try { persistProfiles(); } catch { }
            throw;
        }

        return true;
    }

    internal static bool DeleteProfile(
        List<SavedProviderProfile> profiles,
        ref string activeProfileId,
        Func<bool> persistProfiles,
        Action<string> deleteTarget,
        out SavedProviderProfile? deleted)
    {
        deleted = null;
        if (profiles.Count <= 1) return false;

        string previousActiveId = activeProfileId;
        int idx = profiles.FindIndex(p => p.Id == previousActiveId);
        if (idx < 0) idx = 0;
        var current = profiles[idx];

        profiles.RemoveAt(idx);
        activeProfileId = profiles[0].Id;

        if (!persistProfiles())
        {
            profiles.Insert(idx, current);
            activeProfileId = previousActiveId;
            return false;
        }

        try
        {
            ForgetProfileKeys(edited: null, current, profiles, deleteTarget);
        }
        catch
        {
            profiles.Insert(idx, current);
            activeProfileId = previousActiveId;
            try { persistProfiles(); } catch { }
            throw;
        }

        deleted = current;
        return true;
    }

    internal static bool ApplyLocalPreset(
        List<SavedProviderProfile> profiles,
        ref string activeProfileId,
        LocalLlmPreset preset,
        Func<bool> persistProfiles,
        Action<string> deleteTarget,
        out SavedProviderProfile? applied)
    {
        applied = null;
        string normalizedPresetUrl = preset.BaseUrl.TrimEnd('/');
        int existingIdx = profiles.FindIndex(p =>
            string.Equals((p.BaseUrl ?? "").TrimEnd('/'), normalizedPresetUrl, StringComparison.OrdinalIgnoreCase)
            || string.Equals(p.Name.Trim(), preset.ProfileName, StringComparison.OrdinalIgnoreCase));

        string previousActiveId = activeProfileId;
        SavedProviderProfile? previous = existingIdx >= 0 ? profiles[existingIdx] : null;
        SavedProviderProfile target = previous != null
            ? previous with
            {
                Provider = preset.Provider,
                BaseUrl = preset.BaseUrl,
                Region = "",
                JsonMode = preset.JsonMode,
                TimeoutSeconds = preset.DefaultTimeoutSeconds,
                RememberKey = false
            }
            : new SavedProviderProfile(
                Id: Guid.NewGuid().ToString("N"),
                Name: preset.ProfileName,
                Provider: preset.Provider,
                Model: "",
                BaseUrl: preset.BaseUrl,
                Region: "",
                CertificateSha256: null,
                JsonMode: preset.JsonMode,
                CachedModels: null,
                TimeoutSeconds: preset.DefaultTimeoutSeconds,
                RememberKey: false);

        if (existingIdx >= 0) profiles[existingIdx] = target;
        else profiles.Add(target);
        activeProfileId = target.Id;

        if (!persistProfiles())
        {
            if (existingIdx >= 0) profiles[existingIdx] = previous!;
            else if (profiles.Count > 0 && profiles[^1].Id == target.Id) profiles.RemoveAt(profiles.Count - 1);
            activeProfileId = previousActiveId;
            return false;
        }

        if (previous != null)
        {
            var editedOptions = new ProviderOptions(target.Provider, target.Model, "", target.BaseUrl, target.Region);
            try
            {
                ForgetProfileKeys(editedOptions, previous, profiles, deleteTarget);
            }
            catch
            {
                if (existingIdx >= 0) profiles[existingIdx] = previous;
                else if (profiles.Count > 0 && profiles[^1].Id == target.Id) profiles.RemoveAt(profiles.Count - 1);
                activeProfileId = previousActiveId;
                try { persistProfiles(); } catch { }
                throw;
            }
        }

        applied = target;
        return true;
    }
}

internal static class FontPreviewCacheHelper
{
    /// <summary>
    /// Isolates each cached font inside its own per-hash subdirectory so WPF's
    /// <c>Fonts.GetFontFamilies(dirUri)</c> enumerates only that single font file
    /// and DirectWrite never locks custom user font files.
    /// </summary>
    internal static string ResolveIsolatedCachePath(string cacheRoot, byte[] fontBytes, string? sourceFilePath)
    {
        string ext = !string.IsNullOrEmpty(sourceFilePath) ? System.IO.Path.GetExtension(sourceFilePath) : ".ttf";
        if (string.IsNullOrWhiteSpace(ext)) ext = ".ttf";
        string fontDir = System.IO.Path.Combine(cacheRoot, Identity.Hash(fontBytes)[..16]);
        return System.IO.Path.Combine(fontDir, "font" + ext.ToLowerInvariant());
    }
}
