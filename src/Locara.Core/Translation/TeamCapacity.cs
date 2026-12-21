using System.Net;
using System.Text;
using System.Text.Json;

namespace Locara.Core;

public sealed record TeamCapacitySnapshot(int RequestedWorkers, int EffectiveWorkers, int ActiveWorkers, ProviderErrorKind Reason);

internal sealed class TeamCapacity(int workers)
{
    private const int EstimatedLoopbackContextTokens = 8192;
    private const int StableRequestsPerIncrease = 4;
    private readonly object sync = new();
    private readonly Dictionary<string, RouteState> routes = new(StringComparer.Ordinal);
    private readonly int requested = Math.Max(1, workers);
    private TaskCompletionSource changed = NewSignal();
    private int active;

    internal TeamCapacitySnapshot Snapshot
    {
        get
        {
            lock (sync)
            {
                var restricted = routes.Values.MinBy(route => route.Limit);
                return new(requested, restricted?.Limit ?? requested, active,
                    restricted?.Reason ?? ProviderErrorKind.Unknown);
            }
        }
    }

    // Models and profiles on a loopback server can share the same inference resources.
    // This address is an in-memory routing key and is never part of a diagnostic or snapshot.
    internal static string RouteKey(ProviderOptions options, string fallbackKey)
    {
        if (!LocalLlmPresets.IsLocalEndpoint(options)) return fallbackKey;
        var uri = ApiProvider.ResolveBaseAddress(options);
        return $"{uri.Scheme}://loopback:{uri.Port}";
    }

    internal static bool ExceedsContext(TeamRequest request, ProviderOptions route, IEnumerable<string> sources,
        bool enforceSoftLimit = true)
    {
        int? limit = route.ContextWindowTokens is > 0 ? route.ContextWindowTokens
            : enforceSoftLimit && LocalLlmPresets.IsLocalEndpoint(route) ? EstimatedLoopbackContextTokens : null;
        if (!limit.HasValue) return false;

        // Account for framing and reserve for an Arabic response, JSON and review notes.
        // This is a conservative planning estimate because tokenizer and reasoning budgets vary.
        long input = 64 + EstimateTokens(request.Instructions) + EstimateTokens(request.Data);
        foreach (var turn in request.History ?? [])
            if (turn != null) input += 12 + EstimateTokens(turn.Content ?? "");
        long expectedOutput = 256;
        foreach (var source in sources)
            expectedOutput += 24 + Math.Max(16, 2 * EstimateTokens(source))
                + (request.Role == "reviewer" ? 48 : 0);
        return input + expectedOutput > limit.Value * 9L / 10;
    }

    private static long EstimateTokens(string value) => (Encoding.UTF8.GetByteCount(value) + 1L) / 2;

    internal async Task<Lease> EnterAsync(string key, CancellationToken cancellation)
    {
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            Task wait;
            lock (sync)
            {
                if (!routes.TryGetValue(key, out var route))
                    routes.Add(key, route = new RouteState(requested));
                if (active < requested && route.Active < route.Limit)
                {
                    active++;
                    route.Active++;
                    return new Lease(this, route, route.Generation);
                }
                wait = changed.Task;
            }
            await wait.WaitAsync(cancellation).ConfigureAwait(false);
        }
    }

    private void Leave(RouteState route, int generation, ProviderErrorKind outcome, bool succeeded)
    {
        lock (sync)
        {
            active--;
            route.Active--;
            if (generation == route.Generation)
            {
                if (outcome is ProviderErrorKind.CapacityExhausted or ProviderErrorKind.Overloaded or ProviderErrorKind.RateLimited)
                {
                    route.Limit = Math.Max(1, route.Limit / 2);
                    route.Reason = route.Limit < requested ? outcome : ProviderErrorKind.Unknown;
                    route.Stable = 0;
                    route.Generation++;
                }
                else if (succeeded && route.Limit < requested && ++route.Stable >= StableRequestsPerIncrease)
                {
                    route.Limit++;
                    if (route.Limit == requested) route.Reason = ProviderErrorKind.Unknown;
                    route.Stable = 0;
                }
                else if (!succeeded)
                    route.Stable = 0;
            }
            var signal = changed;
            changed = NewSignal();
            signal.TrySetResult();
        }
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal sealed class RouteState(int limit)
    {
        internal int Active, Limit = limit, Stable, Generation;
        internal ProviderErrorKind Reason;
    }

    internal sealed class Lease(TeamCapacity owner, RouteState route, int generation) : IDisposable
    {
        private int disposed;
        private ProviderErrorKind outcome;
        private bool succeeded;

        internal void Succeeded() => succeeded = true;
        internal void Failed(Exception error) => outcome = ProviderRetry.Kind(error);

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
                owner.Leave(route, generation, outcome, succeeded);
        }
    }
}

internal static class ProviderRetry
{
    internal static ProviderErrorKind Kind(Exception error) => error switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.Unauthorized } => ProviderErrorKind.Authentication,
        HttpRequestException { StatusCode: HttpStatusCode.Forbidden } => ProviderErrorKind.PermissionDenied,
        ProviderHttpException { Kind: not ProviderErrorKind.Unknown } http => http.Kind,
        HttpRequestException { StatusCode: HttpStatusCode.RequestTimeout } => ProviderErrorKind.Timeout,
        HttpRequestException { StatusCode: HttpStatusCode.RequestEntityTooLarge } => ProviderErrorKind.ContextLengthExceeded,
        HttpRequestException { StatusCode: { } status } => ProviderErrorSanitizer.ClassifyStatusCode(status),
        HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } => ProviderErrorKind.SecureConnection,
        HttpRequestException { HttpRequestError: HttpRequestError.UserAuthenticationError } => ProviderErrorKind.Authentication,
        TimeoutException or TaskCanceledException => ProviderErrorKind.Timeout,
        HttpRequestException or IOException => ProviderErrorKind.NetworkError,
        JsonException or InvalidDataException or KeyNotFoundException => ProviderErrorKind.InvalidResponse,
        _ => ProviderErrorKind.Unknown
    };

    internal static bool IsAmbiguous(Exception error) => Kind(error) == ProviderErrorKind.Timeout
        || (Kind(error) == ProviderErrorKind.NetworkError &&
            error is not HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError }
            and not ProviderConnectionException);

    internal static int MaxRetries(Exception error) => Kind(error) switch
    {
        ProviderErrorKind.ServerError or ProviderErrorKind.Overloaded or ProviderErrorKind.RateLimited
            or ProviderErrorKind.InvalidResponse => 2,
        ProviderErrorKind.NetworkError when !IsAmbiguous(error) => 2,
        _ => 0
    };

    internal static TimeSpan Delay(Exception error, int failedAttempt)
    {
        double backoff = Math.Pow(2, Math.Clamp(failedAttempt - 1, 0, 4));
        double retryAfter = error is ProviderHttpException { RetryAfter: { } delay }
            ? Math.Clamp(delay.TotalSeconds, 0, 120) : 0;
        return TimeSpan.FromSeconds(Math.Max(backoff, retryAfter)) + TimeSpan.FromMilliseconds(Random.Shared.Next(100, 501));
    }
}

// Only raised for transport signals that establish the request never reached the backend.
internal sealed class ProviderConnectionException()
    : HttpRequestException(HttpRequestError.ConnectionError,
        ProviderErrorSanitizer.FormatTransportError(HttpRequestError.ConnectionError));
