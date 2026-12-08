namespace Locara.Core;

public sealed record LocalLlmPreset(
    string Id,
    string Name,
    string ProfileName,
    string Provider,
    string BaseUrl,
    int DefaultWorkers,
    int DefaultBatchSize,
    int DefaultTimeoutSeconds,
    bool JsonMode);

/// <summary>
/// Built-in 1-click presets and loopback detection for local OpenAI-compatible LLM servers
/// (Ollama and LM Studio) reusing Locara's standard OpenAI-compatible HTTP transport.
/// </summary>
public static class LocalLlmPresets
{
    public static LocalLlmPreset Ollama { get; } = new(
        Id: "ollama",
        Name: "Ollama",
        ProfileName: "Ollama (محلي)",
        Provider: "openai-compatible",
        BaseUrl: "http://localhost:11434/v1",
        DefaultWorkers: 1,
        DefaultBatchSize: 8,
        DefaultTimeoutSeconds: 300,
        JsonMode: false);

    public static LocalLlmPreset LmStudio { get; } = new(
        Id: "lm-studio",
        Name: "LM Studio",
        ProfileName: "LM Studio (محلي)",
        Provider: "openai-compatible",
        BaseUrl: "http://localhost:1234/v1",
        DefaultWorkers: 1,
        DefaultBatchSize: 8,
        DefaultTimeoutSeconds: 300,
        JsonMode: false);

    public static IReadOnlyList<LocalLlmPreset> All { get; } = [Ollama, LmStudio];

    public static LocalLlmPreset? Find(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        string trimmed = id.Trim();
        return All.FirstOrDefault(p =>
            p.Id.Equals(trimmed, StringComparison.OrdinalIgnoreCase)
            || p.Name.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsLocalEndpoint(string? provider, string? baseUrl)
    {
        if (!string.Equals(provider?.Trim(), "openai-compatible", StringComparison.OrdinalIgnoreCase))
            return false;
        if (string.IsNullOrWhiteSpace(baseUrl))
            return false;
        return Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out var uri) && uri.IsLoopback;
    }

    public static bool IsLocalEndpoint(ProviderOptions? options) =>
        options != null && IsLocalEndpoint(options.Provider, options.BaseUrl);

    public static ProviderOptions ToProviderOptions(LocalLlmPreset preset, string model = "")
    {
        ArgumentNullException.ThrowIfNull(preset);
        return new ProviderOptions(
            Provider: preset.Provider,
            Model: model ?? "",
            ApiKey: "",
            BaseUrl: preset.BaseUrl,
            Region: "",
            BatchSize: preset.DefaultBatchSize,
            JsonMode: preset.JsonMode,
            TimeoutSeconds: preset.DefaultTimeoutSeconds);
    }
}
