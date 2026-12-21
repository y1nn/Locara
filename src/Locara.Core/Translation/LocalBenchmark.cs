using System.Diagnostics;
using System.Net;
using System.Text.Json;

namespace Locara.Core;

public sealed record BenchmarkTrial(int Workers, int BatchSize, int Requests, int Failed,
    double MedianMs, double P95Ms, double LinesPerSecond, ProviderErrorKind? FirstError)
{
    public double FailureRate => (double)Failed / Requests;
    public bool Stable => Requests >= 4 && Failed == 0 && P95Ms <= 3 * Math.Max(1, MedianMs);
}

public sealed record BenchmarkResult(IReadOnlyList<BenchmarkTrial> Trials, bool BudgetReached, double? WarmupMs = null)
{
    public BenchmarkTrial? Suggested => Trials.Where(t => t.Stable)
        .OrderByDescending(t => t.LinesPerSecond).ThenBy(t => t.Workers).ThenBy(t => t.BatchSize).FirstOrDefault();
}

/// <summary>Explicit, synthetic calibration only. No project, retry, fallback or settings writes.</summary>
public static class LocalBenchmark
{
    private const string Instructions = "Translate each entry to Arabic. Return a JSON object mapping each id to its translated string, without commentary.";
    private static readonly string[] Samples = [
        "Open the northern gate.", "Follow the blue lantern.", "Where is the watchtower?", "Save the current route.",
        "The courier is waiting.", "Return to the bridge.", "Choose another path.", "Find the missing compass."
    ];

    public static bool Supports(ProviderOptions options)
    {
        if (!LocalLlmPresets.IsLocalEndpoint(options)) return false;
        var endpoint = ApiProvider.ResolveEndpoint(options);
        return endpoint.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || (IPAddress.TryParse(endpoint.IdnHost, out var address) && IPAddress.IsLoopback(address));
    }

    public static async Task<BenchmarkResult> RunAsync(ProviderOptions options, int maxWorkers,
        IProgress<BenchmarkTrial>? progress = null, CancellationToken cancellation = default)
    {
        if (!Supports(options) || maxWorkers < 1 || options.BatchSize < 1) throw new ArgumentException();
        cancellation.ThrowIfCancellationRequested();
        using var transport = options.Transport == null ? ApiProvider.BenchmarkHandler(options) : null;
        var route = options with { Transport = options.Transport ?? transport };
        var results = new List<BenchmarkTrial>();
        int requests = 0, characters = 0, units = 0;
        double? warmup = null;
        foreach (var size in new[] { 2, 8 }.Select(n => Math.Min(n, options.BatchSize)).Distinct().Where(n => n > 0))
        {
            foreach (int workers in new[] { 1, 2, 4 }.Where(n => n <= maxWorkers))
            {
                var samples = new List<(double Ms, ProviderErrorKind? Error)>();
                var timer = Stopwatch.StartNew();
                bool reached = false;
                while (samples.Count < 4)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var wave = Enumerable.Range(1, workers).Select(w => JsonSerializer.Serialize(new
                    {
                        entries = Enumerable.Range(0, size).Select(i => new
                        {
                            id = i.ToString(System.Globalization.CultureInfo.InvariantCulture),
                            source = Samples[i] + " " + (requests + w)
                        })
                    })).ToArray();
                    int cost = wave.Sum(data => data.Length + Instructions.Length);
                    if (requests + workers > options.MaxRequests || characters + cost > options.MaxCharacters
                        || units + workers * size > (options.MaxUnits ?? int.MaxValue))
                    {
                        if (samples.Count == 0) return new(results, true, warmup);
                        reached = true;
                        break;
                    }
                    requests += workers;
                    characters += cost;
                    units += workers * size;
                    var completed = await Task.WhenAll(wave.Select(data => Probe(route, data, size, cancellation))).ConfigureAwait(false);
                    // Charge the initial single-worker probe against all caps. Exclude successful
                    // model loading from measured latency when there is room for a full trial.
                    if (requests == 1 && completed[0].Error == null && options.MaxRequests >= 5
                        && options.MaxCharacters >= cost * 5 && (options.MaxUnits ?? int.MaxValue) >= size * 5)
                    {
                        warmup = completed[0].Ms;
                        timer.Restart();
                        continue;
                    }
                    samples.AddRange(completed);
                    if (samples.Any(s => s.Error != null)) break;
                }
                timer.Stop();
                var times = samples.Select(s => s.Ms).Order().ToArray();
                var failure = samples.FirstOrDefault(s => s.Error != null).Error;
                var passed = samples.Count(s => s.Error == null);
                var trial = new BenchmarkTrial(workers, size, samples.Count, samples.Count - passed,
                    (times[(times.Length - 1) / 2] + times[times.Length / 2]) / 2, times[^1],
                    passed * size / Math.Max(timer.Elapsed.TotalSeconds, 0.000001), failure);
                results.Add(trial);
                progress?.Report(trial);
                // Never raise load after a failed wave, including ambiguous delivery.
                if (failure != null || reached) return new(results, reached, warmup);
            }
        }
        return new(results, false, warmup);
    }

    private static async Task<(double Ms, ProviderErrorKind? Error)> Probe(ProviderOptions options, string data,
        int size, CancellationToken cancellation)
    {
        var clock = Stopwatch.StartNew();
        try
        {
            var response = await new ApiProvider(options).RequestStructuredWithUsage(Instructions, data, cancellation).ConfigureAwait(false);
            using var json = JsonDocument.Parse(response.Content);
            var expected = Enumerable.Range(0, size).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToHashSet();
            bool valid = json.RootElement.ValueKind == JsonValueKind.Object
                && json.RootElement.EnumerateObject().All(entry => expected.Remove(entry.Name)
                    && entry.Value.ValueKind == JsonValueKind.String && ArabicTextEngine.HasArabic(entry.Value.GetString()!))
                && expected.Count == 0;
            return (clock.Elapsed.TotalMilliseconds, valid ? null : ProviderErrorKind.InvalidResponse);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            cancellation.ThrowIfCancellationRequested();
            return (clock.Elapsed.TotalMilliseconds, ProviderRetry.Kind(ex));
        }
    }
}

public sealed partial class ApiProvider
{
    internal static HttpClientHandler BenchmarkHandler(ProviderOptions options)
    {
        var pin = CertificatePin(options, ResolveEndpoint(options));
        var handler = CreateHandler();
        handler.UseProxy = false;
        if (pin != null)
            handler.ServerCertificateCustomValidationCallback = (_, certificate, chain, errors) =>
                MatchesCertificatePin(pin, certificate, chain, errors);
        return handler;
    }
}
