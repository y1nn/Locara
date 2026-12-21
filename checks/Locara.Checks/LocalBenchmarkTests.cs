using Locara.Core;
using System.Net;
using System.Text.Json;
using Xunit;

namespace Locara.Checks;

public class LocalBenchmarkTests
{
    private sealed class Server(bool malformed = false, bool echo = false) : HttpMessageHandler
    {
        internal int Calls;
        internal int Peak;
        private int active;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken token)
        {
            Interlocked.Increment(ref Calls);
            lock (this) Peak = Math.Max(Peak, ++active);
            try
            {
                await Task.Delay(20, token);
                using var body = JsonDocument.Parse(await req.Content!.ReadAsStringAsync(token));
                var messages = body.RootElement.GetProperty("messages");
                using var data = JsonDocument.Parse(messages[1].GetProperty("content").GetString()!);
                var entries = data.RootElement.GetProperty("entries");
                var reply = entries.EnumerateArray().ToDictionary(e => e.GetProperty("id").GetString()!,
                    e => echo ? e.GetProperty("source").GetString() : "ترجمة");
                string content = malformed ? "{\"0\":\"a\",\"0\":\"b\"}" : JsonSerializer.Serialize(reply);
                return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(
                    new { choices = new[] { new { message = new { content } } } })) };
            }
            finally { lock (this) active--; }
        }
    }

    private static ProviderOptions Options(Server server) => TestHelpers.ScopedOptions with
        { BatchSize = 8, MaxRequests = 25, Transport = server };

    [Fact]
    public async Task SyntheticBenchmarkSamplesWorkerAndBatchSizesWithoutChangingOptions()
    {
        using var server = new Server();
        var options = Options(server);
        var result = await LocalBenchmark.RunAsync(options, 4);
        Assert.Equal(25, server.Calls);
        Assert.True(result.WarmupMs > 0);
        Assert.Equal(4, server.Peak);
        Assert.Equal(6, result.Trials.Count);
        Assert.All(result.Trials, trial =>
        {
            Assert.Equal(0, trial.Failed);
            Assert.True(trial.LinesPerSecond > 0 && trial.MedianMs > 0 && trial.P95Ms >= trial.MedianMs);
        });
        Assert.Equal(8, options.BatchSize);
        Assert.Equal(25, options.MaxRequests);
        Assert.Equal(result.Trials.Where(t => t.Stable).MaxBy(t => t.LinesPerSecond), result.Suggested);
    }

    [Theory]
    [InlineData("https://remote.invalid/v1")]
    [InlineData("https://localhost.invalid/v1")]
    [InlineData("http://127.0.0.1@remote.invalid/v1")]
    public async Task NeverUsesRemoteEndpoints(string url)
    {
        using var server = new Server();
        await Assert.ThrowsAsync<ArgumentException>(() => LocalBenchmark.RunAsync(Options(server) with { BaseUrl = url }, 2));
        Assert.Equal(0, server.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BadResponseStopsBeforeEscalationAndDoesNotRecommend(bool echo)
    {
        using var server = new Server(malformed: !echo, echo: echo);
        var result = await LocalBenchmark.RunAsync(Options(server), 4);
        Assert.Equal(1, server.Calls);
        Assert.Null(result.Suggested);
        Assert.Equal(1d, Assert.Single(result.Trials).FailureRate);
        Assert.Equal(ProviderErrorKind.InvalidResponse, result.Trials[0].FirstError);
    }

    [Fact]
    public async Task BudgetAndCancellationBoundSyntheticRequests()
    {
        using var server = new Server();
        var options = Options(server);
        Assert.True((await LocalBenchmark.RunAsync(options with { MaxCharacters = 10 }, 4)).BudgetReached);
        Assert.True((await LocalBenchmark.RunAsync(options with { MaxUnits = 1 }, 4)).BudgetReached);
        Assert.Equal(0, server.Calls);
        var limited = await LocalBenchmark.RunAsync(options with { MaxRequests = 3 }, 4);
        Assert.Equal(3, Assert.Single(limited.Trials).Requests);
        Assert.True(limited.BudgetReached);
        Assert.Null(limited.Suggested);
        using var stop = new CancellationTokenSource();
        var task = LocalBenchmark.RunAsync(options, 4, cancellation: stop.Token);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Equal(4, server.Calls);
    }

    [Fact]
    public void RecommendationDiscardsFastButUnstableOrFailedRuns()
    {
        var stable = new BenchmarkTrial(1, 2, 4, 0, 100, 110, 8, null);
        var report = new BenchmarkResult([stable, stable with { P95Ms = 900, LinesPerSecond = 15 },
            stable with { Failed = 1, LinesPerSecond = 18 }], false);
        Assert.Same(stable, report.Suggested);
    }
}
