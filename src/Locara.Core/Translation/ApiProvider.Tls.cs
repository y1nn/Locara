using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace Locara.Core;

public sealed partial class ApiProvider
{
    private const int MaxProviderResponseBytes = 8 * 1024 * 1024;

    private static byte[]? CertificatePin(ProviderOptions options, Uri address)
    {
        if (string.IsNullOrWhiteSpace(options.CertificateSha256)) return null;
        if (!options.Provider.Equals("openai-compatible", StringComparison.OrdinalIgnoreCase) || address.Scheme != Uri.UriSchemeHttps)
            throw new ArgumentException("بصمة الشهادة متاحة لاتصال OpenAI-compatible عبر HTTPS.");

        string hex = string.Concat(options.CertificateSha256.Where(value => value != ':' && !char.IsWhiteSpace(value)));
        if (hex.Length != 64 || !hex.All(Uri.IsHexDigit))
            throw new ArgumentException("أدخل بصمة SHA-256 لشهادة الخادم، وهي 64 خانة سداسية عشرية.");
        return Convert.FromHexString(hex);
    }

    internal static HttpClientHandler CreateHandler() => new() { AllowAutoRedirect = false, UseCookies = false };

    private static async Task<JsonDocument> SendRequest(HttpRequestMessage request, ProviderOptions options,
        CancellationToken cancellation, bool inspectPrivateCertificate = false)
    {
        Authenticate(request, options);
        var address = request.RequestUri!;
        byte[]? pin = CertificatePin(options, address);
        bool inspect = inspectPrivateCertificate && pin == null && address.Scheme == Uri.UriSchemeHttps
            && options.Provider.Equals("openai-compatible", StringComparison.OrdinalIgnoreCase);
        string? observedFingerprint = null;
        // Keep sockets authenticated by a private certificate separate from the default trust pool.
        using var handler = options.Transport != null || (pin == null && !inspect) ? null : CreateHandler();
        if (handler != null)
        {
            handler.ServerCertificateCustomValidationCallback = (_, certificate, chain, errors) =>
            {
                if (pin != null) return MatchesCertificatePin(pin, certificate, chain, errors);
                if (errors == SslPolicyErrors.None) return true;
                if (certificate != null && IsUntrustedSelfSignedCertificate(certificate, chain, errors))
                    observedFingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);
                return false;
            };
        }
        using var requestClient = (options.Transport ?? handler) is { } transport
            ? new HttpClient(transport, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan }
            : null;

        var requestTimeout = ResolveRequestTimeout(options);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeoutCts.CancelAfter(requestTimeout);

        try
        {
            using var response = await (requestClient ?? Client).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
            if (!response.IsSuccessStatusCode)
            {
                // Classify bounded error codes against a closed allowlist; never forward provider prose or reason phrases.
                var retryAfter = ParseRetryAfter(response.Headers.RetryAfter, DateTimeOffset.UtcNow);
                var kind = await ProviderErrorSanitizer.ClassifyHttpErrorAsync(response, timeoutCts.Token);
                string safeProvider = ProviderErrorSanitizer.NormalizeProviderId(options.Provider);
                string message = ProviderErrorSanitizer.FormatHttpErrorMessage(
                    request.Method, response.StatusCode, kind, safeProvider, retryAfter);
                throw new ProviderHttpException(message, response.StatusCode, retryAfter, kind, safeProvider);
            }

            var body = await ProviderErrorSanitizer.ReadBoundedBodyAsync(response.Content, MaxProviderResponseBytes, timeoutCts.Token);
            if (body == null)
                throw new InvalidDataException("تجاوز حجم استجابة المزوّد الحد الأقصى (8 ميبيبايت).");
            var payload = body.Value;
            if (payload.Span.StartsWith("\uFEFF"u8)) payload = payload[3..];
            JsonDocument json;
            try { json = JsonDocument.Parse(payload); }
            catch (JsonException) { throw new InvalidDataException("أعاد الخادم استجابة JSON غير صالحة."); }
            if (options.ApiKey.Length > 0 && ContainsCredential(json.RootElement, options.ApiKey))
            {
                json.Dispose();
                throw new InvalidDataException("رُفضت استجابة تحتوي بيانات اعتماد.");
            }
            return json;
        }
        catch (ProviderHttpException)
        {
            throw;
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            throw new OperationCanceledException("أُلغي طلب المزوّد.", cancellation);
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested)
        {
            throw new TimeoutException($"انتهت مهلة انتظار استجابة الخادم ({(int)requestTimeout.TotalSeconds} ثانية).");
        }
        catch (TimeoutException)
        {
            throw new TimeoutException($"انتهت مهلة انتظار استجابة الخادم ({(int)requestTimeout.TotalSeconds} ثانية).");
        }
        catch (OperationCanceledException)
        {
            throw new HttpRequestException(HttpRequestError.ConnectionError, "انقطع اتصال طلب المزوّد قبل اكتماله.");
        }
        catch (AuthenticationException)
        {
            throw new HttpRequestException(HttpRequestError.SecureConnectionError,
                "تعذّر التحقق من اتصال HTTPS مع خادم المزوّد. تحقق من صلاحية الشهادة.");
        }
        catch (SocketException)
        {
            throw new HttpRequestException(HttpRequestError.ConnectionError,
                ProviderErrorSanitizer.FormatTransportError(HttpRequestError.ConnectionError));
        }
        catch (HttpRequestException error) when (error.HttpRequestError == HttpRequestError.SecureConnectionError)
        {
            if (observedFingerprint != null)
                throw new PrivateServerCertificateException(address, observedFingerprint, null);
            string detail = pin == null
                ? "تحقق من اسم الخادم وصلاحية شهادته وثقة Windows بها."
                : "تحقق من تطابق بصمة الشهادة وصلاحيتها لهذا العنوان. إذا جددت الشهادة، أفرغ حقل البصمة واضغط «جلب النماذج» لمراجعتها.";
            if (pin == null && !inspect && options.Provider.Equals("openai-compatible", StringComparison.OrdinalIgnoreCase))
                detail += " إذا كانت الشهادة ذاتية التوقيع، اضغط «جلب النماذج» لمراجعتها.";
            throw new HttpRequestException(HttpRequestError.SecureConnectionError,
                $"تعذّر التحقق من اتصال HTTPS مع خادم المزوّد. {detail}");
        }
        catch (HttpRequestException error) when (error is
            { HttpRequestError: HttpRequestError.ConnectionError, InnerException: SocketException { SocketErrorCode: SocketError.ConnectionRefused } })
        {
            throw new ProviderConnectionException();
        }
        catch (HttpRequestException error)
        {
            throw new HttpRequestException(error.HttpRequestError,
                ProviderErrorSanitizer.FormatTransportError(error.HttpRequestError), null, error.StatusCode);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or FormatException
            or ArgumentException or NotSupportedException or ObjectDisposedException)
        {
            throw new HttpRequestException("تعذّر إرسال أو قراءة طلب المزوّد.");
        }
    }

    // Check decoded property names and string values before model IDs, pagination cursors or generated text can leave this boundary.
    private static bool ContainsCredential(JsonElement value, string key) => value.ValueKind switch
    {
        JsonValueKind.String => ProviderCredentialScope.ContainsKey(value.GetString()!, key),
        JsonValueKind.Array => value.EnumerateArray().Any(item => ContainsCredential(item, key)),
        JsonValueKind.Object => value.EnumerateObject().Any(item =>
            ProviderCredentialScope.ContainsKey(item.Name, key) || ContainsCredential(item.Value, key)),
        _ => false
    };

    private static bool MatchesCertificatePin(byte[] pin, X509Certificate2? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        if (certificate == null || !CryptographicOperations.FixedTimeEquals(pin, certificate.GetCertHash(HashAlgorithmName.SHA256)))
            return false;
        return errors == SslPolicyErrors.None || IsUntrustedSelfSignedCertificate(certificate, chain, errors);
    }

    private static bool IsUntrustedSelfSignedCertificate(X509Certificate2 certificate, X509Chain? chain, SslPolicyErrors errors) =>
        errors == SslPolicyErrors.RemoteCertificateChainErrors && chain is { ChainElements.Count: 1, ChainStatus.Length: > 0 }
        && certificate.SubjectName.RawData.AsSpan().SequenceEqual(certificate.IssuerName.RawData)
        && chain.ChainStatus.All(status => status.Status == X509ChainStatusFlags.UntrustedRoot);
}

public sealed class PrivateServerCertificateException(Uri endpoint, string fingerprint, Exception? cause)
    : HttpRequestException(HttpRequestError.SecureConnectionError,
        "قدّم خادم المزوّد شهادة HTTPS ذاتية التوقيع. راجع بصمتها قبل اعتمادها.", cause)
{
    public Uri Endpoint { get; } = endpoint;
    public string Fingerprint { get; } = fingerprint;
}
