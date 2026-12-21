using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class TeamCapacityTests
{
    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "Context size has been exceeded.", ProviderErrorKind.ContextLengthExceeded, 0)]
    [InlineData(HttpStatusCode.InternalServerError, "failed to find free space in the KV cache.", ProviderErrorKind.CapacityExhausted, 0)]
    [InlineData(HttpStatusCode.InternalServerError, "cannot truncate prompt with n_keep (9000) >= n_ctx (8192).", ProviderErrorKind.ContextLengthExceeded, 0)]
    [InlineData(HttpStatusCode.InternalServerError, "failed to find a free KV cache slot.", ProviderErrorKind.CapacityExhausted, 0)]
    [InlineData(HttpStatusCode.InternalServerError, "Unexpected failure mentioning failed to find a free KV cache slot.", ProviderErrorKind.ServerError, 2)]
    [InlineData(HttpStatusCode.Unauthorized, "failed to find a free KV cache slot.", ProviderErrorKind.Authentication, 0)]
    [InlineData(HttpStatusCode.Forbidden, "failed to find a free KV cache slot.", ProviderErrorKind.PermissionDenied, 0)]
    [InlineData(HttpStatusCode.TooManyRequests, "provider request was throttled.", ProviderErrorKind.RateLimited, 2)]
    public async Task HttpClassificationKeepsOnlyClosedSignals(HttpStatusCode status, string message,
        ProviderErrorKind expected, int maxRetries)
    {
        const string privateMarker = "FixturePrivateContent";
        const string providerAddress = "https://local-fixture.invalid/v1";
        using var transport = new FakeTransport(_ => new HttpResponseMessage(status)
        {
            ReasonPhrase = privateMarker,
            Content = new StringContent(JsonSerializer.Serialize(new
            {
                error = new { message = $"{message} {privateMarker} {providerAddress}" }
            }), Encoding.UTF8, "application/json"),
            Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(15)) }
        });
        var options = new ProviderOptions("openai-compatible", "fixture", "fixture-key", providerAddress)
        {
            Transport = transport
        };
        var error = await Assert.ThrowsAsync<ProviderHttpException>(() =>
            new ApiProvider(options).Translate([new Unit { Id = "row", Source = "Fixture line" }],
                new Dictionary<string, string>(), default));

        Assert.Equal(expected, error.Kind);
        Assert.Equal(maxRetries, ProviderRetry.MaxRetries(error));
        Assert.False(ProviderRetry.IsAmbiguous(error));
        Assert.DoesNotContain(privateMarker, error.ToString());
        Assert.DoesNotContain(providerAddress, error.ToString());
        Assert.DoesNotContain(options.ApiKey, error.ToString());
        string arabic = ProviderErrorSanitizer.SanitizeDiagnostic(error, english: false);
        Assert.Contains("المزوّد", arabic);
        string persisted = ProviderErrorSanitizer.SanitizeDiagnostic(error);
        Assert.Contains(ProviderErrorSanitizer.Describe(expected, false), ProviderErrorSanitizer.LocalizeDiagnostic(persisted, false));
        Assert.DoesNotContain(privateMarker, arabic);
        Assert.DoesNotContain(providerAddress, arabic);
        if (status == HttpStatusCode.TooManyRequests)
            Assert.InRange(ProviderRetry.Delay(error, 1), TimeSpan.FromSeconds(15.1), TimeSpan.FromSeconds(15.5));
    }

    [Fact]
    public async Task OnlyConfirmedPreDeliveryNetworkFailuresCanRetry()
    {
        using var refused = new FakeTransport(_ => throw new HttpRequestException(HttpRequestError.ConnectionError,
            "fixture-private-error", new SocketException((int)SocketError.ConnectionRefused)));
        var options = new ProviderOptions("openai-compatible", "fixture", "", "http://127.0.0.1:1234/v1")
        {
            Transport = refused
        };
        var error = await Assert.ThrowsAnyAsync<HttpRequestException>(() =>
            new ApiProvider(options).RequestStructured("fixture", "{}", default));
        Assert.False(ProviderRetry.IsAmbiguous(error));
        Assert.Equal(2, ProviderRetry.MaxRetries(error));
        Assert.DoesNotContain("fixture-private-error", error.ToString());
        Assert.InRange(ProviderRetry.Delay(error, 4), TimeSpan.FromSeconds(8.1), TimeSpan.FromSeconds(8.5));

        using var ended = new FakeTransport(_ => throw new HttpRequestException(HttpRequestError.ResponseEnded,
            "fixture-private-error"));
        var uncertain = await Assert.ThrowsAnyAsync<HttpRequestException>(() =>
            new ApiProvider(options with { Transport = ended }).RequestStructured("fixture", "{}", default));
        Assert.True(ProviderRetry.IsAmbiguous(uncertain));
        Assert.Equal(0, ProviderRetry.MaxRetries(uncertain));
        Assert.DoesNotContain("fixture-private-error", uncertain.ToString());
        Assert.True(ProviderRetry.IsAmbiguous(new TimeoutException()));
        Assert.Equal(0, ProviderRetry.MaxRetries(new TimeoutException()));
        Assert.False(ProviderRetry.IsAmbiguous(new HttpRequestException(HttpRequestError.NameResolutionError)));
    }

    [Fact]
    public async Task ContentionReducesOneRouteAndStableRequestsRestoreItsCapacity()
    {
        const string route = "loopback-fixture";
        var capacity = new TeamCapacity(4);
        var first = await capacity.EnterAsync(route, default);
        var second = await capacity.EnterAsync(route, default);
        var third = await capacity.EnterAsync(route, default);
        var fourth = await capacity.EnterAsync(route, default);

        Assert.Equal(new TeamCapacitySnapshot(4, 4, 4, ProviderErrorKind.Unknown), capacity.Snapshot);
        var overload = new ProviderHttpException("fixture", HttpStatusCode.InternalServerError,
            kind: ProviderErrorKind.CapacityExhausted);
        first.Failed(overload);
        first.Dispose();
        second.Failed(overload);
        second.Dispose();
        // These failures came from the same burst and count as one contraction.
        Assert.Equal(new TeamCapacitySnapshot(4, 2, 2, ProviderErrorKind.CapacityExhausted), capacity.Snapshot);
        using var cts = new CancellationTokenSource();
        var blocked = capacity.EnterAsync(route, cts.Token);
        Assert.False(blocked.IsCompleted);
        using (var independent = await capacity.EnterAsync("separate-route", default))
            independent.Succeeded();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => blocked);

        third.Succeeded();
        third.Dispose();
        fourth.Succeeded();
        fourth.Dispose();

        for (int request = 1; request <= 8; request++)
        {
            using (var stable = await capacity.EnterAsync(route, default))
                stable.Succeeded();
            int expected = request < 4 ? 2 : request < 8 ? 3 : 4;
            Assert.Equal(expected, capacity.Snapshot.EffectiveWorkers);
        }
        Assert.Equal(new TeamCapacitySnapshot(4, 4, 0, ProviderErrorKind.Unknown), capacity.Snapshot);
    }

    [Fact]
    public async Task SingleWorkerIsPreservedAndGeneric500DoesNotSignalContention()
    {
        var single = new TeamCapacity(1);
        using (var request = await single.EnterAsync("fixture", default))
            request.Failed(new ProviderHttpException("fixture", HttpStatusCode.ServiceUnavailable,
                kind: ProviderErrorKind.Overloaded));
        Assert.Equal(1, single.Snapshot.EffectiveWorkers);

        var parallel = new TeamCapacity(4);
        using (var request = await parallel.EnterAsync("fixture", default))
            request.Failed(new ProviderHttpException("fixture", HttpStatusCode.InternalServerError,
                kind: ProviderErrorKind.ServerError));
        Assert.Equal(4, parallel.Snapshot.EffectiveWorkers);
        Assert.Equal(ProviderErrorKind.Unknown, parallel.Snapshot.Reason);
    }

    [Fact]
    public void TextBudgetIncludesHistoryPromptAndExpectedRoleOutput()
    {
        var local = new ProviderOptions("openai-compatible", "fixture", "", "http://127.0.0.1:1234/v1");
        var cloud = local with { BaseUrl = "https://provider.invalid/v1" };
        Assert.Equal(TeamCapacity.RouteKey(local, "profile-a"),
            TeamCapacity.RouteKey(local with { BaseUrl = "http://localhost:1234/v1", Model = "other" }, "profile-b"));
        Assert.NotEqual(TeamCapacity.RouteKey(local, "profile-a"),
            TeamCapacity.RouteKey(local with { BaseUrl = "http://localhost:2234/v1" }, "profile-b"));
        Assert.Equal("profile-c", TeamCapacity.RouteKey(cloud, "profile-c"));

        var request = new TeamRequest("translator", "fixture", new string('i', 120), new string('d', 80));
        Assert.False(TeamCapacity.ExceedsContext(request, local, ["Fixture"]));
        var bounded = local with { ContextWindowTokens = 550 };
        Assert.False(TeamCapacity.ExceedsContext(request, bounded, ["Fixture"]));
        Assert.True(TeamCapacity.ExceedsContext(request with { Role = "reviewer" }, bounded, ["Fixture"]));
        var excessive = request with { History = [new ChatTurn("user", new string('h', 16_000))] };
        Assert.True(TeamCapacity.ExceedsContext(excessive, local, ["Fixture"]));
        Assert.False(TeamCapacity.ExceedsContext(excessive, local, ["Fixture"], enforceSoftLimit: false));
        Assert.False(TeamCapacity.ExceedsContext(excessive, cloud, ["Fixture"]));
        Assert.True(TeamCapacity.ExceedsContext(excessive, cloud with { ContextWindowTokens = 1000 },
            ["Fixture"], enforceSoftLimit: false));
        Assert.True(TeamCapacity.ExceedsContext(request, local, [new string('s', 9_000)]));
    }

    [Theory]
    [InlineData("""{"b":"B","a":"A","a":"wrong","outside":"unused"}""")]
    [InlineData("""[{"id":"b","translation":"B"},{"id":"a","text":"A"},{"id":"a","target":"wrong"},{"id":"outside","target":"unused"}]""")]
    [InlineData("""{"b":{"id":"b","target":"B"},"a":{"id":"outside","target":"wrong"}}""")]
    [InlineData("""{"b":"B","outside":{"id":"a","target":"wrong"},"a":"A"}""")]
    [InlineData("""[{"id":"b","translation":"B"},{"id":"a","ID":"outside","target":"wrong"},{"id":"a","target":"A"}]""")]
    [InlineData("""{"b":"B","a":{"translation":"A","text":"wrong"}}""")]
    public void InconsistentOrDuplicateIdsQuarantineOnlyAffectedRows(string content)
    {
        var parsed = ApiProvider.ReadTranslationsAndTermsPartial(content, ["a", "b"], out var missing, out _);
        Assert.Equal("B", Assert.Single(parsed).Value);
        Assert.Equal("a", Assert.Single(missing));
        Assert.Throws<InvalidDataException>(() => ApiProvider.ReadTranslations(content, ["a", "b"]));
    }

    [Theory]
    [InlineData("{\"b\":\"B\"}\n{\"a\":")]
    [InlineData("```json\n{\"b\":\"B\"}\n```\n```json\n{\"a\":\"A\"}\n```")]
    [InlineData("{\"a\":\"A\"}\n```json\n{\"b\":\"B\"}\n```")]
    [InlineData("""{"translations":{"a":"A"},"results":{"b":"B"}}""")]
    public void CompetingOrTruncatedEnvelopesCannotBeUsedForPartialWrites(string content)
    {
        Assert.Throws<InvalidDataException>(() => ApiProvider.ReadTranslationsAndTermsPartial(
            content, ["a", "b"], out _, out _));
    }

    private sealed class FakeTransport(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
