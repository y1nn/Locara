using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Locara.Core;

public enum ProviderErrorKind
{
    Unknown = 0,
    Authentication,
    PermissionDenied,
    QuotaOrBilling,
    RateLimited,
    InvalidRequest,
    ModelOrEndpointNotFound,
    ContextLengthExceeded,
    RedirectBlocked,
    ServerError,
    Overloaded,
    CapacityExhausted,
    Timeout,
    NetworkError,
    SecureConnection,
    InvalidResponse
}

public static partial class ProviderErrorSanitizer
{
    private const int MaxErrorClassificationBytes = 16 * 1024;
    private const int DefaultMaxDiagnosticLength = 300;
    private const string Redacted = "[REDACTED]";

    [GeneratedRegex(@"[\r\n\t\p{Cc}]+", RegexOptions.Compiled)]
    private static partial Regex ControlWhitespaceRegex();

    [GeneratedRegex(@"(?i)\b(authorization|proxy-authorization|x-api-key|x-goog-api-key|ocp-apim-subscription-key)\s*[:=]\s*(?:(?:bearer|basic)\s+)?[^\s,;'" + "\"" + @"<>]+", RegexOptions.Compiled)]
    private static partial Regex SensitiveHeaderRegex();

    [GeneratedRegex(@"(?i)\bbearer\s+[A-Za-z0-9\-._~+/=]{6,}", RegexOptions.Compiled)]
    private static partial Regex BearerTokenRegex();

    [GeneratedRegex(@"\bBasic\s+(?=[A-Za-z0-9+/]*[0-9+/=]|[A-Za-z][A-Za-z0-9+/]*[A-Z])[A-Za-z0-9+/]{8,}={0,2}\b", RegexOptions.Compiled)]
    private static partial Regex BasicAuthTokenRegex();

    [GeneratedRegex(@"(https?://)[^/\s@]+@", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex UrlUserInfoRegex();

    [GeneratedRegex(@"(?i)([?&])(?:key|api[_-]?key|token|access[_-]?token|auth|secret|sig|signature|password)=[^&#\s'" + "\"" + @"<>]+", RegexOptions.Compiled)]
    private static partial Regex SensitiveQueryParamRegex();

    [GeneratedRegex(@"\b(?:sk-(?:ant-|proj-)?[A-Za-z0-9_\-]{12,}|AIza[0-9A-Za-z\-_]{20,}|gh[pousr]_[A-Za-z0-9]{16,}|nfp_[A-Za-z0-9]{16,}|eyJ[A-Za-z0-9_\-]{8,}\.[A-Za-z0-9_\-]{8,}\.[A-Za-z0-9_\-]{6,})\b", RegexOptions.Compiled)]
    private static partial Regex KnownSecretTokenRegex();

    [GeneratedRegex(@"\A(?:context size has been exceeded|cannot truncate prompt with n_keep \([0-9]{1,9}\) >= n_ctx \([0-9]{1,9}\)|the number of tokens to keep from the initial prompt is greater than the context length|the input length \([0-9]{1,9}\) exceeds the context length \([0-9]{1,9}\))(?:[.!]|\s*\z)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ContextErrorRegex();

    [GeneratedRegex(@"\A(?:failed to find free space in the kv cache|failed to find a free kv cache slot|no available kv cache slots|could not allocate a kv cache slot)(?:[.!]|\s*\z)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CapacityErrorRegex();

    public static string NormalizeProviderId(string? provider) => (provider ?? "").Trim().ToLowerInvariant() switch
    {
        "gemini" => "gemini",
        "anthropic" => "anthropic",
        "azure" => "azure",
        "deepseek" => "deepseek",
        "openai-compatible" => "openai-compatible",
        _ => "provider"
    };

    internal static async Task<ProviderErrorKind> ClassifyHttpErrorAsync(HttpResponseMessage response, CancellationToken cancellation)
    {
        var fallback = ClassifyStatusCode(response.StatusCode);
        if (fallback is ProviderErrorKind.RedirectBlocked or ProviderErrorKind.Authentication
            or ProviderErrorKind.PermissionDenied || response.Content == null)
            return fallback;

        ReadOnlyMemory<byte>? bytes;
        try
        {
            bytes = await ReadBoundedBodyAsync(response.Content, MaxErrorClassificationBytes, cancellation);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellation.IsCancellationRequested)
        {
            return fallback;
        }

        if (bytes == null || bytes.Value.IsEmpty) return fallback;
        return ClassifyErrorJson(bytes.Value, response.StatusCode, fallback);
    }

    internal static ProviderErrorKind ClassifyStatusCode(HttpStatusCode statusCode)
    {
        int code = (int)statusCode;
        if (code is >= 300 and <= 399) return ProviderErrorKind.RedirectBlocked;
        return code switch
        {
            401 => ProviderErrorKind.Authentication,
            402 => ProviderErrorKind.QuotaOrBilling,
            403 => ProviderErrorKind.PermissionDenied,
            404 => ProviderErrorKind.ModelOrEndpointNotFound,
            408 => ProviderErrorKind.Timeout,
            413 => ProviderErrorKind.ContextLengthExceeded,
            429 => ProviderErrorKind.RateLimited,
            400 or 422 => ProviderErrorKind.InvalidRequest,
            503 or 529 => ProviderErrorKind.Overloaded,
            >= 500 => ProviderErrorKind.ServerError,
            _ => ProviderErrorKind.Unknown
        };
    }

    private static ProviderErrorKind ClassifyErrorJson(ReadOnlyMemory<byte> bytes, HttpStatusCode statusCode, ProviderErrorKind fallback)
    {
        try
        {
            using var doc = JsonDocument.Parse(bytes, ApiProvider.LenientJson);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0)
                root = root[0];
            if (root.ValueKind != JsonValueKind.Object) return fallback;

            bool hasNestedError = root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object;
            JsonElement errorObj = hasNestedError ? err : root;

            ProviderErrorKind? mapped = null;

            // Check Gemini details[].reason first because it disambiguates BILLING_DISABLED / API_KEY_INVALID from RESOURCE_EXHAUSTED.
            if (errorObj.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Array)
            {
                foreach (var detail in details.EnumerateArray())
                {
                    if (detail.ValueKind != JsonValueKind.Object) continue;
                    if (ReadCodeToken(detail, "reason") is { } reason && MapAllowlistedCode(reason) is { } mappedDetail)
                    {
                        mapped = mappedDetail;
                        if (mapped != ProviderErrorKind.InvalidRequest) break;
                    }
                }
            }

            if (mapped is null or ProviderErrorKind.InvalidRequest)
            {
                foreach (string field in new[] { "code", "type", "status" })
                {
                    if (ReadCodeToken(errorObj, field) is { } token && MapAllowlistedCode(token) is { } candidate)
                    {
                        if (candidate != ProviderErrorKind.InvalidRequest || mapped == null)
                            mapped = candidate;
                        if (mapped != ProviderErrorKind.InvalidRequest) break;
                    }
                }
            }

            if (hasNestedError && mapped is null or ProviderErrorKind.InvalidRequest)
            {
                foreach (string field in new[] { "code", "type", "status" })
                {
                    if (ReadCodeToken(root, field) is { } token && MapAllowlistedCode(token) is { } candidate)
                    {
                        if (candidate != ProviderErrorKind.InvalidRequest || mapped == null)
                            mapped = candidate;
                        if (mapped != ProviderErrorKind.InvalidRequest) break;
                    }
                }
            }

            // Narrow static billing detection for providers (e.g. Anthropic) that signal depleted credits via invalid_request_error.
            if ((int)statusCode is 400 or 402 or 403 or 429
                && mapped is null or ProviderErrorKind.InvalidRequest or ProviderErrorKind.RateLimited
                && errorObj.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.String
                && HasStaticBillingMarker(msg.GetString()))
            {
                return ProviderErrorKind.QuotaOrBilling;
            }

            if (mapped is null or ProviderErrorKind.InvalidRequest or ProviderErrorKind.Overloaded
                && (int)statusCode is 400 or 422 or 500 or 503
                && ReadErrorMessage(errorObj) is { } message)
            {
                if (ContextErrorRegex().IsMatch(message)) return ProviderErrorKind.ContextLengthExceeded;
                if (CapacityErrorRegex().IsMatch(message)) return ProviderErrorKind.CapacityExhausted;
            }

            if (mapped is { } resolved)
            {
                // Do not let a generic invalid_request_error downgrade a more specific HTTP status classification.
                if (resolved == ProviderErrorKind.InvalidRequest
                    && fallback is not (ProviderErrorKind.Unknown or ProviderErrorKind.InvalidRequest))
                    return fallback;
                return resolved;
            }
        }
        catch (JsonException) { }

        return fallback;
    }

    private static string? ReadErrorMessage(JsonElement obj)
    {
        if (obj.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String)
            return message.GetString()?.Trim();
        return obj.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String
            ? error.GetString()?.Trim() : null;
    }

    private static string? ReadCodeToken(JsonElement obj, string property)
    {
        if (!obj.TryGetProperty(property, out var prop)) return null;
        return prop.ValueKind switch
        {
            JsonValueKind.String => prop.GetString()?.Trim(),
            JsonValueKind.Number => prop.GetRawText(),
            _ => null
        };
    }

    private static ProviderErrorKind? MapAllowlistedCode(string code) => code.ToLowerInvariant() switch
    {
        "invalid_api_key" or "authentication_error" or "unauthenticated" or "api_key_invalid"
            or "401000" or "401001" => ProviderErrorKind.Authentication,
        "permission_error" or "permission_denied" or "access_denied" or "403000" => ProviderErrorKind.PermissionDenied,
        "insufficient_quota" or "billing_hard_limit_reached" or "billing_error" or "billing_not_active"
            or "billing_disabled" or "credit_balance_too_low" or "insufficient_balance"
            or "402000" or "403001" or "429001" => ProviderErrorKind.QuotaOrBilling,
        "rate_limit_exceeded" or "rate_limit_error" or "resource_exhausted"
            or "429000" or "429002" => ProviderErrorKind.RateLimited,
        "context_length_exceeded" or "prompt_too_long" or "max_tokens_exceeded" => ProviderErrorKind.ContextLengthExceeded,
        "kv_cache_full" or "kv_cache_exhausted" or "no_available_kv_cache_slot" => ProviderErrorKind.CapacityExhausted,
        "model_not_found" or "not_found_error" or "not_found" or "deployment_not_found" => ProviderErrorKind.ModelOrEndpointNotFound,
        "overloaded_error" or "unavailable" or "service_unavailable" => ProviderErrorKind.Overloaded,
        "invalid_request_error" or "invalid_argument" or "bad_request" => ProviderErrorKind.InvalidRequest,
        _ => null
    };

    private static bool HasStaticBillingMarker(string? message)
    {
        if (string.IsNullOrEmpty(message)) return false;
        return message.Contains("credit balance is too low", StringComparison.OrdinalIgnoreCase)
            || message.Contains("insufficient balance", StringComparison.OrdinalIgnoreCase)
            || message.Contains("insufficient quota", StringComparison.OrdinalIgnoreCase)
            || message.Contains("billing hard limit", StringComparison.OrdinalIgnoreCase);
    }

    internal static string FormatHttpErrorMessage(HttpMethod method, HttpStatusCode statusCode, ProviderErrorKind kind,
        string provider, TimeSpan? retryAfter, bool? english = null)
    {
        int code = (int)statusCode;
        string safeProvider = NormalizeProviderId(provider);
        bool useEnglish = english ?? method != HttpMethod.Get;
        string retrySuffix = retryAfter is { } delay && delay > TimeSpan.Zero
            ? useEnglish ? $" (Retry-After: {Math.Ceiling(delay.TotalSeconds):0}s)"
                : $" (مهلة إعادة المحاولة {Math.Ceiling(delay.TotalSeconds):0} ث)"
            : "";
        string prefix = method == HttpMethod.Get
            ? useEnglish ? "Could not list models" : "تعذّر جلب النماذج"
            : useEnglish ? "Provider request failed" : "تعذّر تنفيذ طلب المزوّد";
        return $"{prefix} (HTTP {code} · {safeProvider}){retrySuffix}. {Describe(kind, useEnglish)}";
    }

    public static string Describe(ProviderErrorKind kind, bool english) => kind switch
    {
        ProviderErrorKind.Authentication => english ? "Authentication failed. Verify the API key for this connection."
            : "فشلت المصادقة. تحقّق من مفتاح API لهذا الاتصال.",
        ProviderErrorKind.PermissionDenied => english ? "Access denied. Verify account permissions for this connection."
            : "رُفض الوصول. تحقّق من صلاحيات الحساب لهذا الاتصال.",
        ProviderErrorKind.QuotaOrBilling => english ? "Check account credit, quota or billing settings."
            : "تحقّق من رصيد الحساب أو حصته أو إعدادات الفوترة.",
        ProviderErrorKind.RateLimited => english ? "The provider limited request frequency. Retry after the wait."
            : "بلغت الطلبات الحدّ المسموح به. أعد المحاولة بعد انتهاء المهلة.",
        ProviderErrorKind.ModelOrEndpointNotFound => english ? "Verify the model name and API address."
            : "تحقّق من اسم النموذج وعنوان API.",
        ProviderErrorKind.ContextLengthExceeded => english ? "The request exceeds a size or context limit. Reduce the batch size or choose a model with a larger context."
            : "تجاوز الطلب حدّ الحجم أو السياق. قلّل حجم الدفعة أو اختر نموذجًا بسياق أوسع.",
        ProviderErrorKind.InvalidRequest => english ? "The provider rejected the request. Check model and request settings."
            : "رفض المزوّد الطلب. تحقّق من إعدادات النموذج والطلب.",
        ProviderErrorKind.RedirectBlocked => english ? "The endpoint redirected the request. Verify the API address."
            : "أعاد الخادم توجيه الطلب. تحقّق من عنوان API.",
        ProviderErrorKind.CapacityExhausted => english ? "The model reported insufficient inference capacity. Reduce concurrent workers or batch size."
            : "أبلغ النموذج عن عدم توفّر سعة كافية للاستدلال. قلّل عدد العاملين المتزامنين أو حجم الدفعة.",
        ProviderErrorKind.Overloaded => english ? "The provider reported temporary unavailability. Try again after the wait."
            : "أبلغ المزوّد عن عدم توفّر الخدمة مؤقتًا. أعد المحاولة بعد انتهاء المهلة.",
        ProviderErrorKind.ServerError => english ? "The provider returned a server error. Check the service and retry."
            : "أعاد المزوّد خطأ في الخادم. تحقّق من الخدمة وأعد المحاولة.",
        ProviderErrorKind.Timeout => english ? "The request timed out and delivery is uncertain. Check the provider before retrying."
            : "انتهت مهلة الطلب وحالة وصوله غير مؤكدة. تحقّق من المزوّد قبل إعادة المحاولة.",
        ProviderErrorKind.NetworkError => english ? "The connection to the provider failed. Check the network and provider availability."
            : "تعذّر الاتصال بالمزوّد. تحقّق من الشبكة وتوفّر خدمة المزوّد.",
        ProviderErrorKind.SecureConnection => english ? "The HTTPS connection could not be verified. Check the provider certificate."
            : "تعذّر التحقّق من اتصال HTTPS. تحقّق من شهادة المزوّد.",
        ProviderErrorKind.InvalidResponse => english ? "The provider returned an invalid response. Retry the affected entries."
            : "أعاد المزوّد استجابة غير صالحة. أعد محاولة النصوص المتأثرة.",
        _ => english ? "Check the provider and request settings before retrying."
            : "تحقّق من المزوّد وإعدادات الطلب قبل إعادة المحاولة."
    };

    internal static string FormatTransportError(HttpRequestError error) => error switch
    {
        HttpRequestError.NameResolutionError => "تعذّر الوصول إلى خادم المزوّد (فشل حل اسم النطاق DNS).",
        HttpRequestError.ConnectionError => "تعذّر الاتصال بخادم المزوّد (فشل اتصال الشبكة).",
        HttpRequestError.ProxyTunnelError => "تعذّر الاتصال عبر الخادم الوكيل (Proxy).",
        HttpRequestError.ResponseEnded => "انقطع اتصال خادم المزوّد قبل اكتمال الاستجابة.",
        HttpRequestError.InvalidResponse or HttpRequestError.HttpProtocolError => "أعاد خادم المزوّد استجابة HTTP غير صالحة.",
        HttpRequestError.UserAuthenticationError => "تعذّرت المصادقة مع الخادم الوكيل أو المزوّد.",
        HttpRequestError.SecureConnectionError => "تعذّر التحقق من اتصال HTTPS مع خادم المزوّد.",
        _ => "تعذّر الاتصال بخادم المزوّد."
    };

    public static string SanitizeDiagnostic(Exception error, IEnumerable<string>? knownSecrets = null,
        int maxLength = DefaultMaxDiagnosticLength) => SanitizeDiagnostic(error, true, knownSecrets, maxLength);

    public static string SanitizeDiagnostic(Exception error, bool english, IEnumerable<string>? knownSecrets = null,
        int maxLength = DefaultMaxDiagnosticLength)
    {
        ArgumentNullException.ThrowIfNull(error);
        if (error is HttpRequestException { StatusCode: { } status } http)
            return FormatHttpErrorMessage(HttpMethod.Post, status, ProviderRetry.Kind(error),
                (error as ProviderHttpException)?.Provider ?? "", (http as ProviderHttpException)?.RetryAfter, english);
        if (error is HttpRequestException or TimeoutException or TaskCanceledException or IOException)
            return Describe(ProviderRetry.Kind(error), english);
        if (error is JsonException or InvalidDataException or KeyNotFoundException)
            return Describe(ProviderErrorKind.InvalidResponse, english);
        if (error is OperationCanceledException and not TaskCanceledException)
            return "أُلغي الطلب.";
        return SanitizeText(error.Message, knownSecrets, maxLength);
    }

    // A saved diagnostic may have been produced under a different UI language.
    // Reconstruct only known descriptions, never display a provider's arbitrary body.
    public static string LocalizeDiagnostic(string text, bool english)
    {
        foreach (var kind in Enum.GetValues<ProviderErrorKind>())
        {
            string original = Describe(kind, !english);
            if (text == original) return Describe(kind, english);
            if ((text.StartsWith("Provider request failed (HTTP ", StringComparison.Ordinal)
                || text.StartsWith("تعذّر تنفيذ طلب المزوّد (HTTP ", StringComparison.Ordinal))
                && text.EndsWith(original, StringComparison.Ordinal))
            {
                int start = text.IndexOf("HTTP ", StringComparison.Ordinal) + 5;
                if (int.TryParse(text.AsSpan(start, 3), out int status) && status is >= 100 and < 600)
                    return $"HTTP {status} · {Describe(kind, english)}";
            }
        }
        return text;
    }

    public static string SanitizeUserFacing(Exception error, IEnumerable<string>? knownSecrets = null)
    {
        ArgumentNullException.ThrowIfNull(error);
        if (error is JsonException)
            return "أعاد الخادم استجابة JSON غير صالحة.";
        string raw = error.Message ?? "";
        if (raw.Length == 0) return "";
        string redacted = RedactSecrets(raw, knownSecrets);
        return redacted.Length > 2000 ? redacted[..2000].TrimEnd() + "…" : redacted;
    }

    public static string SanitizeText(string? text, IEnumerable<string>? knownSecrets = null,
        int maxLength = DefaultMaxDiagnosticLength)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        string cleaned = ControlWhitespaceRegex().Replace(text, " ").Trim();
        cleaned = RedactSecrets(cleaned, knownSecrets);
        if (maxLength > 0 && cleaned.Length > maxLength)
            cleaned = cleaned[..maxLength].TrimEnd() + "…";
        return cleaned;
    }

    internal static bool IsSafePromptRetryHint(string? error)
    {
        if (string.IsNullOrWhiteSpace(error)) return false;
        return error.StartsWith("نقصت ", StringComparison.Ordinal)
            || error.StartsWith("أعاد النموذج دفعة بصيغة غير صالحة", StringComparison.Ordinal)
            || error.StartsWith("أعاد الفريق استجابة", StringComparison.Ordinal)
            || error.StartsWith("أعاد الخادم استجابة JSON غير صالحة", StringComparison.Ordinal)
            || error.StartsWith("استجابة الفريق", StringComparison.Ordinal)
            || error.StartsWith("يتطلب كل نص قراراً", StringComparison.Ordinal)
            || error.StartsWith("تعذّر تحديد معرّف النص", StringComparison.Ordinal)
            || error.StartsWith("صيغة استجابة الفريق", StringComparison.Ordinal);
    }

    internal static string SanitizeJsonReviewsColumn(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return "";
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return SanitizeText(json, maxLength: 0);

            bool changed = false;
            using var ms = new MemoryStream();
            using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions
            {
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            }))
            {
                WriteSanitizedReviewElement(doc.RootElement, writer, ref changed);
            }
            return changed ? Encoding.UTF8.GetString(ms.ToArray()) : json;
        }
        catch (JsonException)
        {
            return SanitizeText(json, maxLength: 0);
        }
    }

    private static void WriteSanitizedReviewElement(JsonElement element, Utf8JsonWriter writer, ref bool changed)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var prop in element.EnumerateObject())
                {
                    writer.WritePropertyName(prop.Name);
                    if (prop.Name.Equals("reason", StringComparison.OrdinalIgnoreCase)
                        && prop.Value.ValueKind == JsonValueKind.String)
                    {
                        string original = prop.Value.GetString() ?? "";
                        string sanitized = SanitizeText(original);
                        if (!string.Equals(original, sanitized, StringComparison.Ordinal))
                            changed = true;
                        writer.WriteStringValue(sanitized);
                    }
                    else
                    {
                        WriteSanitizedReviewElement(prop.Value, writer, ref changed);
                    }
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                    WriteSanitizedReviewElement(item, writer, ref changed);
                writer.WriteEndArray();
                break;
            default:
                element.WriteTo(writer);
                break;
        }
    }

    private static string RedactSecrets(string text, IEnumerable<string>? knownSecrets)
    {
        string result = text;
        if (knownSecrets != null)
        {
            foreach (string secret in knownSecrets)
            {
                if (string.IsNullOrEmpty(secret)) continue;
                result = ReplaceSecretValue(result, secret);
                if (secret.Length >= 8)
                {
                    string encoded = Uri.EscapeDataString(secret);
                    if (!encoded.Equals(secret, StringComparison.Ordinal))
                        result = ReplaceExactCaseInsensitive(result, encoded);
                }
            }
        }

        result = UrlUserInfoRegex().Replace(result, $"$1{Redacted}@");
        result = SensitiveQueryParamRegex().Replace(result, $"$1{Redacted}");
        result = SensitiveHeaderRegex().Replace(result, Redacted);
        result = BearerTokenRegex().Replace(result, Redacted);
        result = BasicAuthTokenRegex().Replace(result, Redacted);
        result = KnownSecretTokenRegex().Replace(result, Redacted);
        return result;
    }

    private static string ReplaceSecretValue(string text, string secret)
    {
        if (!ProviderCredentialScope.ContainsKey(text, secret)) return text;
        if (secret.Length >= 8)
            return text.Replace(secret, Redacted, StringComparison.Ordinal);

        var sb = new StringBuilder(text.Length);
        int pos = 0;
        while (pos < text.Length)
        {
            int idx = text.IndexOf(secret, pos, StringComparison.Ordinal);
            if (idx < 0)
            {
                sb.Append(text, pos, text.Length - pos);
                break;
            }
            int end = idx + secret.Length;
            bool boundary = (idx == 0 || !char.IsLetterOrDigit(text[idx - 1]))
                && (end == text.Length || !char.IsLetterOrDigit(text[end]));
            if (boundary)
            {
                sb.Append(text, pos, idx - pos);
                sb.Append(Redacted);
                pos = end;
            }
            else
            {
                sb.Append(text, pos, idx - pos + 1);
                pos = idx + 1;
            }
        }
        return sb.ToString();
    }

    private static string ReplaceExactCaseInsensitive(string text, string needle)
    {
        if (needle.Length == 0 || text.IndexOf(needle, StringComparison.OrdinalIgnoreCase) < 0)
            return text;
        var sb = new StringBuilder(text.Length);
        int pos = 0;
        while (pos < text.Length)
        {
            int idx = text.IndexOf(needle, pos, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
            {
                sb.Append(text, pos, text.Length - pos);
                break;
            }
            sb.Append(text, pos, idx - pos);
            sb.Append(Redacted);
            pos = idx + needle.Length;
        }
        return sb.ToString();
    }

    internal static async Task<ReadOnlyMemory<byte>?> ReadBoundedBodyAsync(
        HttpContent content, int maxBytes, CancellationToken cancellation)
    {
        if (content.Headers.ContentLength > maxBytes) return null;

        var stream = await content.ReadAsStreamAsync(cancellation);
        using var body = new MemoryStream(Math.Min(maxBytes, 4096));
        byte[] buffer = new byte[4096];
        int remaining = maxBytes;
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            // Read one extra byte at the boundary to distinguish a complete body from a truncated prefix.
            int read = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, remaining + 1)), cancellation);
            cancellation.ThrowIfCancellationRequested();
            if (read > remaining) return null;
            if (read == 0) return body.GetBuffer().AsMemory(0, (int)body.Length);
            body.Write(buffer, 0, read);
            remaining -= read;
        }
    }
}
