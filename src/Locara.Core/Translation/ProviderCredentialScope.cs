using System.Text;
using System.Text.Json;

namespace Locara.Core;

public static class ProviderCredentialScope
{
    private static (string Scheme, string Host, int Port) Origin(Uri uri) =>
        (uri.Scheme, uri.IdnHost.ToLowerInvariant(), uri.Port);

    internal static bool SameOrigin(Uri left, Uri right) => Origin(left) == Origin(right);

    internal static bool ContainsKey(string? text, string? key)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(key)) return false;
        // Short local tokens can also occur inside ordinary words. Match them as whole tokens.
        for (int i = text.IndexOf(key, StringComparison.Ordinal); i >= 0; i = text.IndexOf(key, i + 1, StringComparison.Ordinal))
        {
            int end = i + key.Length;
            if (key.Length >= 8 || ((i == 0 || !char.IsLetterOrDigit(text[i - 1]))
                && (end == text.Length || !char.IsLetterOrDigit(text[end])))) return true;
        }
        if (key.Length >= 8)
        {
            string encoded = Uri.EscapeDataString(key);
            if (!encoded.Equals(key, StringComparison.Ordinal)
                && text.IndexOf(encoded, StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
        }
        return false;
    }

    public static string Target(ProviderOptions options, string? profileId)
    {
        var (scheme, host, port) = Origin(ApiProvider.ResolveBaseAddress(options));
        var scope = new { profileId, provider = options.Provider.ToLowerInvariant(), scheme, host, port };
        return "Locara/Profile/v2/" + Identity.Hash(JsonSerializer.SerializeToUtf8Bytes(scope));
    }

    // The old provider targets included the exact configured URL (or default authority).
    // Profile-only targets cannot prove where a key was saved. Never read or migrate them.
    public static string LegacyTarget(ProviderOptions options, string prefix)
    {
        var endpoint = ApiProvider.ResolveBaseAddress(options);
        string connection = options.Provider + "\n" + (options.BaseUrl ?? endpoint.GetLeftPart(UriPartial.Authority));
        return $"{prefix}/Provider/" + Identity.Hash(Encoding.UTF8.GetBytes(connection));
    }

    public static string Read(ProviderOptions options, string? profileId, Func<string, string> readTarget)
    {
        string key = readTarget(Target(options, profileId));
        if (key.Length == 0) key = readTarget(LegacyTarget(options, "Locara"));
        return key.Length > 0 ? key : readTarget(LegacyTarget(options, "Locara2"));
    }

    public static IReadOnlyList<string> TargetsToDelete(ProviderOptions options, string? profileId, bool deleteLegacy = true)
    {
        bool includeLegacy = deleteLegacy || string.IsNullOrWhiteSpace(profileId);
        var targets = new List<string>(includeLegacy ? 3 : 1) { Target(options, profileId) };
        if (includeLegacy)
        {
            targets.Add(LegacyTarget(options, "Locara"));
            targets.Add(LegacyTarget(options, "Locara2"));
        }
        return targets;
    }

    public static void Delete(ProviderOptions options, string? profileId, bool deleteLegacy, Action<string> deleteTarget)
    {
        foreach (string target in TargetsToDelete(options, profileId, deleteLegacy))
            deleteTarget(target);
    }

    public static ProviderOptions FromSession(ProviderOptions options, string? key, string? provider, string? origin)
    {
        if (string.IsNullOrEmpty(key)) return options;
        if (!options.Provider.Equals(provider, StringComparison.OrdinalIgnoreCase)
            || !Uri.TryCreate(origin, UriKind.Absolute, out var trusted)
            || trusted.UserInfo.Length != 0 || trusted.PathAndQuery != "/" || trusted.Fragment.Length != 0
            || !SameOrigin(trusted, ApiProvider.ResolveBaseAddress(options)))
            throw new ArgumentException("Set LOCARA_API_PROVIDER and LOCARA_API_ORIGIN to the trusted destination or unset LOCARA_API_KEY.");
        return options with { ApiKey = key };
    }
}
