using System.Text;
using System.Text.Json;

namespace Locara.Core;

internal interface IAiProviderAdapter
{
    string Name { get; }
    string? DefaultBaseUrl { get; }
    bool RequiresModel { get; }
    bool SupportsChatTeam { get; }
    bool SupportsModelListing { get; }
    string ModelsQueryParameter { get; }

    string BuildRoute(ProviderOptions options);
    void Authenticate(HttpRequestMessage request, ProviderOptions options);
    object BuildTranslateBody(ProviderOptions options, string prompt, IReadOnlyList<string> maskedTexts, double? customTemperature);
    object BuildChatBody(ProviderOptions options, string instructions, IReadOnlyList<ChatTurn> normalizedTurns, string data, double? customTemperature);
    string? ExtractText(JsonElement response);
    TokenUsage ExtractUsage(JsonElement response);
    string? ParseModelsPage(JsonElement root, SortedSet<string> models);
}

internal static class AiProviderAdapters
{
    private static readonly IAiProviderAdapter OpenAiCompatible = new OpenAiCompatibleProviderAdapter(
        name: "openai-compatible",
        defaultBaseUrl: null,
        alwaysJsonObject: false);

    private static readonly IAiProviderAdapter DeepSeek = new OpenAiCompatibleProviderAdapter(
        name: "deepseek",
        defaultBaseUrl: "https://api.deepseek.com/v1",
        alwaysJsonObject: true);

    private static readonly IAiProviderAdapter Gemini = new GeminiProviderAdapter();
    private static readonly IAiProviderAdapter Anthropic = new AnthropicProviderAdapter();
    private static readonly IAiProviderAdapter Azure = new AzureTranslatorProviderAdapter();

    public static IAiProviderAdapter Resolve(string provider) => (provider ?? "").ToLowerInvariant() switch
    {
        "openai-compatible" => OpenAiCompatible,
        "deepseek" => DeepSeek,
        "gemini" => Gemini,
        "anthropic" => Anthropic,
        "azure" => Azure,
        _ => throw new ArgumentException("Unknown translation provider.")
    };

    // Only known stop codes are suitable for diagnostics. Never forward provider-supplied prose.
    internal static string StopCode(string? value) => value switch
    {
        "SAFETY" or "RECITATION" or "MAX_TOKENS" or "BLOCKLIST" or "PROHIBITED_CONTENT" or "STOP"
            or "length" or "stop" or "content_filter" or "max_tokens" or "end_turn" or "refusal" => value,
        _ => ""
    };

    internal static long ReadLong(JsonElement obj, string name, long fallback = 0) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var prop)
            && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt64(out long val) ? val : fallback;

    internal static string? ReadString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    internal static void AddValidModelId(SortedSet<string> models, string? id)
    {
        if (!string.IsNullOrWhiteSpace(id) && id.Length <= 256 && !id.Any(char.IsControl))
            models.Add(id);
    }

    internal static Dictionary<string, string> ParseAzureBatchTranslations(JsonElement root, IReadOnlyList<Unit> units)
    {
        if (root.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("أعاد مزوّد Azure استجابة بتنسيق غير صالح.");
        var rows = root.EnumerateArray().ToList();
        if (rows.Count != units.Count)
            throw new InvalidDataException("Provider result count differs.");
        var result = new Dictionary<string, string>(units.Count, StringComparer.Ordinal);
        for (int i = 0; i < units.Count; i++)
        {
            var row = rows[i];
            if (row.ValueKind != JsonValueKind.Object
                || !row.TryGetProperty("translations", out var translations)
                || translations.ValueKind != JsonValueKind.Array
                || translations.GetArrayLength() == 0
                || translations[0].ValueKind != JsonValueKind.Object
                || !translations[0].TryGetProperty("text", out var textEl)
                || textEl.ValueKind != JsonValueKind.String)
            {
                throw new InvalidDataException("أعاد مزوّد Azure استجابة بتنسيق غير صالح.");
            }
            result[units[i].Id] = textEl.GetString() ?? "";
        }
        return result;
    }

    private sealed class OpenAiCompatibleProviderAdapter(string name, string? defaultBaseUrl, bool alwaysJsonObject) : IAiProviderAdapter
    {
        public string Name => name;
        public string? DefaultBaseUrl => defaultBaseUrl;
        public bool RequiresModel => true;
        public bool SupportsChatTeam => true;
        public bool SupportsModelListing => true;
        public string ModelsQueryParameter => "after_id";

        public string BuildRoute(ProviderOptions options) => "/chat/completions";

        public void Authenticate(HttpRequestMessage request, ProviderOptions options)
        {
            if (options.ApiKey.Length > 0)
                request.Headers.Authorization = new("Bearer", options.ApiKey);
        }

        public object BuildTranslateBody(ProviderOptions options, string prompt, IReadOnlyList<string> maskedTexts, double? customTemperature)
        {
            bool jsonObject = alwaysJsonObject || options.JsonMode;
            var request = new Dictionary<string, object>
            {
                ["model"] = options.Model,
                ["messages"] = new[] { new { role = "user", content = prompt } }
            };
            if (customTemperature is { } temp) request["temperature"] = temp;
            if (jsonObject) request["response_format"] = new { type = "json_object" };
            return request;
        }

        public object BuildChatBody(ProviderOptions options, string instructions, IReadOnlyList<ChatTurn> normalizedTurns, string data, double? customTemperature)
        {
            bool jsonObject = alwaysJsonObject || options.JsonMode;
            var messages = new List<object>(normalizedTurns.Count + 2)
            {
                new { role = "system", content = instructions }
            };
            foreach (var turn in normalizedTurns)
                messages.Add(new { role = turn.Role, content = turn.Content });
            messages.Add(new { role = "user", content = data });

            var request = new Dictionary<string, object>
            {
                ["model"] = options.Model,
                ["messages"] = messages
            };
            if (jsonObject) request["response_format"] = new { type = "json_object" };
            if (customTemperature is { } temp) request["temperature"] = temp;
            return request;
        }

        public string? ExtractText(JsonElement response)
        {
            if (response.ValueKind != JsonValueKind.Object
                || !response.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
                throw new InvalidDataException("أعاد المزوّد استجابة بلا اختيارات (choices فارغة).");
            var first = choices[0];
            if (first.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("أعاد المزوّد استجابة بلا اختيارات (choices فارغة).");
            string finishReason = first.TryGetProperty("finish_reason", out var fr) && fr.ValueKind == JsonValueKind.String
                ? StopCode(fr.GetString()) : "";
            if (first.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object)
            {
                if (message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String)
                {
                    string? value = content.GetString();
                    if (!string.IsNullOrWhiteSpace(value)) return value;
                }
                if (message.TryGetProperty("refusal", out var refusal) && refusal.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(refusal.GetString()))
                    throw new InvalidDataException("رفض النموذج معالجة الدفعة.");
            }
            if (finishReason.Length > 0)
                throw new InvalidDataException($"أنهى النموذج الاستجابة بدون نص ({finishReason}).");
            return null;
        }

        public TokenUsage ExtractUsage(JsonElement response)
        {
            if (response.ValueKind != JsonValueKind.Object
                || !response.TryGetProperty("usage", out var openai) || openai.ValueKind != JsonValueKind.Object)
                return new();
            long input = ReadLong(openai, "prompt_tokens");
            if (input == 0) input = ReadLong(openai, "input_tokens");
            long output = ReadLong(openai, "completion_tokens");
            if (output == 0) output = ReadLong(openai, "output_tokens");
            long total = ReadLong(openai, "total_tokens");
            openai.TryGetProperty("prompt_tokens_details", out var promptDetails);
            openai.TryGetProperty("completion_tokens_details", out var completionDetails);
            long cached = ReadLong(promptDetails, "cached_tokens", ReadLong(openai, "prompt_cache_hit_tokens"));
            long reasoning = ReadLong(completionDetails, "reasoning_tokens");
            return new(input, output, total > 0 ? total : input + output, cached, reasoning);
        }

        public string? ParseModelsPage(JsonElement root, SortedSet<string> models)
        {
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("data", out var entries)
                || entries.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("أعاد الخادم قائمة نماذج بتنسيق غير متوقع.");
            foreach (var entry in entries.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;
                AddValidModelId(models, ReadString(entry, "id"));
            }
            return null;
        }
    }

    private sealed class GeminiProviderAdapter : IAiProviderAdapter
    {
        public string Name => "gemini";
        public string? DefaultBaseUrl => "https://generativelanguage.googleapis.com/v1beta";
        public bool RequiresModel => true;
        public bool SupportsChatTeam => true;
        public bool SupportsModelListing => true;
        public string ModelsQueryParameter => "pageToken";

        public string BuildRoute(ProviderOptions options) =>
            "/models/" + Uri.EscapeDataString(options.Model) + ":generateContent";

        public void Authenticate(HttpRequestMessage request, ProviderOptions options)
        {
            if (options.ApiKey.Length > 0)
                request.Headers.Add("x-goog-api-key", options.ApiKey);
        }

        public object BuildTranslateBody(ProviderOptions options, string prompt, IReadOnlyList<string> maskedTexts, double? customTemperature) =>
            new
            {
                contents = new[] { new { parts = new[] { new { text = prompt } } } },
                generationConfig = new { responseMimeType = "application/json" }
            };

        public object BuildChatBody(ProviderOptions options, string instructions, IReadOnlyList<ChatTurn> normalizedTurns, string data, double? customTemperature)
        {
            var contents = new List<object>(normalizedTurns.Count + 1);
            foreach (var turn in normalizedTurns)
            {
                string gRole = turn.Role == "assistant" ? "model" : "user";
                contents.Add(new { role = gRole, parts = new[] { new { text = turn.Content } } });
            }
            contents.Add(new { role = "user", parts = new[] { new { text = data } } });
            var generationConfig = new Dictionary<string, object> { ["responseMimeType"] = "application/json" };
            if (customTemperature is { } temp) generationConfig["temperature"] = temp;
            return new
            {
                systemInstruction = new { parts = new[] { new { text = instructions } } },
                contents,
                generationConfig
            };
        }

        public string? ExtractText(JsonElement response)
        {
            if (response.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("استجابة مزوّد Gemini لا تحتوي نصاً قابلاً للقراءة.");
            if (!response.TryGetProperty("candidates", out var candidates) || candidates.ValueKind != JsonValueKind.Array || candidates.GetArrayLength() == 0)
            {
                string reason = response.TryGetProperty("promptFeedback", out var fb) && fb.ValueKind == JsonValueKind.Object
                    && fb.TryGetProperty("blockReason", out var br) && br.ValueKind == JsonValueKind.String
                    ? StopCode(br.GetString()) : "";
                throw new InvalidDataException(reason.Length > 0
                    ? $"حظر مزوّد Gemini الاستجابة ({reason})."
                    : "أعاد مزوّد Gemini استجابة بلا نتائج (candidates فارغة).");
            }
            var first = candidates[0];
            if (first.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("استجابة مزوّد Gemini لا تحتوي نصاً قابلاً للقراءة.");
            string finishReason = first.TryGetProperty("finishReason", out var fr) && fr.ValueKind == JsonValueKind.String
                ? StopCode(fr.GetString()) : "";
            if (!first.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Object
                || !content.TryGetProperty("parts", out var parts) || parts.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException(finishReason.Length > 0
                    ? $"أنهى مزوّد Gemini الاستجابة بدون نص ({finishReason})."
                    : "استجابة مزوّد Gemini لا تحتوي نصاً قابلاً للقراءة.");
            }

            var answer = new StringBuilder();
            var fallback = new StringBuilder();
            foreach (var part in parts.EnumerateArray())
            {
                if (part.ValueKind != JsonValueKind.Object
                    || !part.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.String) continue;
                string? value = text.GetString();
                if (string.IsNullOrEmpty(value)) continue;
                fallback.Append(value);
                bool isThought = part.TryGetProperty("thought", out var thought) && thought.ValueKind == JsonValueKind.True;
                if (!isThought) answer.Append(value);
            }
            if (answer.Length > 0) return answer.ToString();
            if (fallback.Length > 0) return fallback.ToString();
            if (finishReason.Length > 0)
                throw new InvalidDataException($"أنهى مزوّد Gemini الاستجابة بنص فارغ ({finishReason}).");
            return null;
        }

        public TokenUsage ExtractUsage(JsonElement response)
        {
            if (response.ValueKind != JsonValueKind.Object
                || !response.TryGetProperty("usageMetadata", out var meta) || meta.ValueKind != JsonValueKind.Object)
                return new();
            long input = ReadLong(meta, "promptTokenCount");
            long output = ReadLong(meta, "candidatesTokenCount");
            long total = ReadLong(meta, "totalTokenCount");
            long cached = ReadLong(meta, "cachedContentTokenCount");
            long thoughts = ReadLong(meta, "thoughtsTokenCount");
            return new(input, output, total > 0 ? total : input + output + thoughts, cached, thoughts);
        }

        public string? ParseModelsPage(JsonElement root, SortedSet<string> models)
        {
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("models", out var entries)
                || entries.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("أعاد الخادم قائمة نماذج بتنسيق غير متوقع.");
            foreach (var entry in entries.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;
                if (!entry.TryGetProperty("supportedGenerationMethods", out var methods)
                    || methods.ValueKind != JsonValueKind.Array
                    || !methods.EnumerateArray().Any(method => method.ValueKind == JsonValueKind.String
                        && method.GetString() == "generateContent")) continue;
                string? id = ReadString(entry, "name");
                if (id?.StartsWith("models/", StringComparison.Ordinal) == true)
                    id = id["models/".Length..];
                AddValidModelId(models, id);
            }
            return ReadString(root, "nextPageToken");
        }
    }

    private sealed class AnthropicProviderAdapter : IAiProviderAdapter
    {
        public string Name => "anthropic";
        public string? DefaultBaseUrl => "https://api.anthropic.com/v1";
        public bool RequiresModel => true;
        public bool SupportsChatTeam => true;
        public bool SupportsModelListing => true;
        public string ModelsQueryParameter => "after_id";

        public string BuildRoute(ProviderOptions options) => "/messages";

        public void Authenticate(HttpRequestMessage request, ProviderOptions options)
        {
            request.Headers.Add("anthropic-version", "2023-06-01");
            if (options.ApiKey.Length > 0)
                request.Headers.Add("x-api-key", options.ApiKey);
        }

        public object BuildTranslateBody(ProviderOptions options, string prompt, IReadOnlyList<string> maskedTexts, double? customTemperature) =>
            new
            {
                model = options.Model,
                max_tokens = 8192,
                messages = new[] { new { role = "user", content = prompt } }
            };

        public object BuildChatBody(ProviderOptions options, string instructions, IReadOnlyList<ChatTurn> normalizedTurns, string data, double? customTemperature)
        {
            var messages = new List<object>(normalizedTurns.Count + 1);
            foreach (var turn in normalizedTurns)
                messages.Add(new { role = turn.Role, content = turn.Content });
            messages.Add(new { role = "user", content = data });

            var request = new Dictionary<string, object>
            {
                ["model"] = options.Model,
                ["max_tokens"] = 8192,
                ["system"] = string.IsNullOrEmpty(instructions) ? "" : new[]
                {
                    new { type = "text", text = instructions, cache_control = new { type = "ephemeral" } }
                },
                ["messages"] = messages
            };
            if (customTemperature is { } temp) request["temperature"] = temp;
            return request;
        }

        public string? ExtractText(JsonElement response)
        {
            if (response.ValueKind != JsonValueKind.Object
                || !response.TryGetProperty("content", out var blocks) || blocks.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("استجابة Anthropic لا تحتوي محتوى نصياً.");
            var answer = new StringBuilder();
            foreach (var block in blocks.EnumerateArray())
            {
                if (block.ValueKind != JsonValueKind.Object) continue;
                bool isTextBlock = !block.TryGetProperty("type", out var type)
                    || (type.ValueKind == JsonValueKind.String && type.GetString() == "text");
                if (isTextBlock && block.TryGetProperty("text", out var value) && value.ValueKind == JsonValueKind.String)
                    answer.Append(value.GetString());
            }
            if (answer.Length > 0) return answer.ToString();
            string stopReason = response.TryGetProperty("stop_reason", out var sr) && sr.ValueKind == JsonValueKind.String
                ? StopCode(sr.GetString()) : "";
            if (stopReason.Length > 0)
                throw new InvalidDataException($"أنهى مزوّد Anthropic الاستجابة بدون نص ({stopReason}).");
            return null;
        }

        public TokenUsage ExtractUsage(JsonElement response)
        {
            if (response.ValueKind != JsonValueKind.Object
                || !response.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object)
                return new();
            long uncached = ReadLong(usage, "input_tokens");
            long cacheCreate = ReadLong(usage, "cache_creation_input_tokens");
            long cacheRead = ReadLong(usage, "cache_read_input_tokens");
            long output = ReadLong(usage, "output_tokens");
            long input = uncached + cacheCreate + cacheRead;
            return new(input, output, input + output, cacheRead);
        }

        public string? ParseModelsPage(JsonElement root, SortedSet<string> models)
        {
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("data", out var entries)
                || entries.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("أعاد الخادم قائمة نماذج بتنسيق غير متوقع.");
            foreach (var entry in entries.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;
                AddValidModelId(models, ReadString(entry, "id"));
            }
            if (root.TryGetProperty("has_more", out var more) && more.ValueKind == JsonValueKind.True)
                return ReadString(root, "last_id") ?? throw new InvalidDataException("أعاد الخادم صفحة نماذج بدون معرّف الصفحة التالية.");
            return null;
        }
    }

    private sealed class AzureTranslatorProviderAdapter : IAiProviderAdapter
    {
        public string Name => "azure";
        public string? DefaultBaseUrl => "https://api.cognitive.microsofttranslator.com";
        public bool RequiresModel => false;
        public bool SupportsChatTeam => false;
        public bool SupportsModelListing => false;
        public string ModelsQueryParameter => "after_id";

        public string BuildRoute(ProviderOptions options) => "/translate?api-version=3.0&to=ar";

        public void Authenticate(HttpRequestMessage request, ProviderOptions options)
        {
            if (!string.IsNullOrWhiteSpace(options.Region))
                request.Headers.Add("Ocp-Apim-Subscription-Region", options.Region);
            if (options.ApiKey.Length > 0)
                request.Headers.Add("Ocp-Apim-Subscription-Key", options.ApiKey);
        }

        public object BuildTranslateBody(ProviderOptions options, string prompt, IReadOnlyList<string> maskedTexts, double? customTemperature) =>
            maskedTexts.Select(text => new { Text = text }).ToArray();

        public object BuildChatBody(ProviderOptions options, string instructions, IReadOnlyList<ChatTurn> normalizedTurns, string data, double? customTemperature) =>
            throw new NotSupportedException("اختر مزوّداً يدعم تعليمات النظام لفريق الترجمة.");

        public string? ExtractText(JsonElement response) =>
            throw new NotSupportedException("اختر مزوّداً يدعم تعليمات النظام لفريق الترجمة.");

        public TokenUsage ExtractUsage(JsonElement response) => new();

        public string? ParseModelsPage(JsonElement root, SortedSet<string> models) => null;
    }
}
