using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class ProviderErrorSanitizationTests
{
    private const string Origin = "https://localhost:8443";
    private const string ActiveSecret = "synthetic-active-key+1/2=3";
    private const string OtherProfileSecret = "synthetic-second-profile-key-99";
    private static readonly string OtherOpenAiKey = "sk-" + "synthetic" + "OpenAiKey0123456789";
    private static readonly string OtherAnthropicKey = "sk-" + "ant-" + "syntheticAnthropic0123456789";
    private static readonly string OtherGoogleKey = "AI" + "za" + "SyntheticGoogleApiKey0123456789";
    private static readonly string SyntheticJwt = "eyJ" + "hbGciOiJIUzI1NiJ9.eyJ" + "zdWIiOiJ0ZXN0In0.sig" + "nature123456";
    private const string UserTranslationText = "ConfidentialDialogue: Elena hid the relic inside Vault Nine.";

    private sealed class MockHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        public MockHandler(Func<HttpRequestMessage, HttpResponseMessage> sync)
            : this((req, _) => Task.FromResult(sync(req))) { }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return respond(request, cancellationToken);
        }
    }

    private sealed class FaultingStream(Exception error) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw error;
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => Task.FromException<int>(error);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromException<int>(error);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static HttpResponseMessage JsonResponse(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static ProviderOptions MakeOptions(HttpMessageHandler handler, string provider = "openai-compatible",
        string? apiKey = ActiveSecret, int timeoutSeconds = 0, TimeSpan? timeoutOverride = null) =>
        new(provider, "fixture-model", apiKey ?? "", Origin + "/v1", TimeoutSeconds: timeoutSeconds)
        {
            Transport = handler,
            TimeoutOverride = timeoutOverride
        };

    private static Task<Dictionary<string, string>> TranslateOne(ProviderOptions options, CancellationToken ct = default) =>
        new ApiProvider(options).Translate([new Unit { Id = "u1", Source = UserTranslationText }], new Dictionary<string, string>(), ct);

    private static void AssertContainsNoSensitiveData(string diagnostic)
    {
        Assert.DoesNotContain(ActiveSecret, diagnostic, StringComparison.Ordinal);
        Assert.DoesNotContain(Uri.EscapeDataString(ActiveSecret), diagnostic, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(OtherProfileSecret, diagnostic, StringComparison.Ordinal);
        Assert.DoesNotContain(OtherOpenAiKey, diagnostic, StringComparison.Ordinal);
        Assert.DoesNotContain(OtherAnthropicKey, diagnostic, StringComparison.Ordinal);
        Assert.DoesNotContain(OtherGoogleKey, diagnostic, StringComparison.Ordinal);
        Assert.DoesNotContain(SyntheticJwt, diagnostic, StringComparison.Ordinal);
        Assert.DoesNotContain("Bearer ", diagnostic, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("x-api-key", diagnostic, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("x-goog-api-key", diagnostic, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("?key=", diagnostic, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("token=secret", diagnostic, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("user:pass@", diagnostic, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(UserTranslationText, diagnostic, StringComparison.Ordinal);
    }

    // Scenarios 1, 2, 3, 6, 7: HTTP 400, 401, 402, 403, 404, 429 (rate-limit & quota), 500, 503, 302 with structured classification & Retry-After
    [Theory]
    [InlineData(HttpStatusCode.BadRequest, """{"error":{"code":"context_length_exceeded","message":"LEAK"}}""", ProviderErrorKind.ContextLengthExceeded, false)]
    [InlineData(HttpStatusCode.BadRequest, """{"type":"error","error":{"type":"invalid_request_error","message":"Your credit balance is too low to access the Anthropic API. LEAK"}}""", ProviderErrorKind.QuotaOrBilling, false)]
    [InlineData(HttpStatusCode.Unauthorized, """{"error":{"type":"authentication_error","code":"invalid_api_key","message":"LEAK"}}""", ProviderErrorKind.Authentication, false)]
    [InlineData(HttpStatusCode.Unauthorized, """{"error":{"type":"invalid_request_error","message":"LEAK"}}""", ProviderErrorKind.Authentication, false)]
    [InlineData(HttpStatusCode.PaymentRequired, """{"error":{"type":"invalid_request_error","message":"Insufficient Balance LEAK"}}""", ProviderErrorKind.QuotaOrBilling, false)]
    [InlineData(HttpStatusCode.Forbidden, """{"error":{"status":"PERMISSION_DENIED","message":"LEAK"}}""", ProviderErrorKind.PermissionDenied, false)]
    [InlineData(HttpStatusCode.NotFound, """{"error":{"code":"model_not_found","message":"LEAK"}}""", ProviderErrorKind.ModelOrEndpointNotFound, false)]
    [InlineData(HttpStatusCode.TooManyRequests, """{"error":{"code":"rate_limit_exceeded","message":"LEAK"}}""", ProviderErrorKind.RateLimited, true)]
    [InlineData(HttpStatusCode.TooManyRequests, """{"error":{"code":"insufficient_quota","type":"insufficient_quota","message":"LEAK"}}""", ProviderErrorKind.QuotaOrBilling, false)]
    [InlineData(HttpStatusCode.TooManyRequests, """{"error":{"status":"RESOURCE_EXHAUSTED","details":[{"reason":"BILLING_DISABLED"}],"message":"LEAK"}}""", ProviderErrorKind.QuotaOrBilling, false)]
    [InlineData(HttpStatusCode.TooManyRequests, """{"error":{"status":"RESOURCE_EXHAUSTED","message":"LEAK"}}""", ProviderErrorKind.RateLimited, true)]
    [InlineData(HttpStatusCode.InternalServerError, """{"error":{"message":"LEAK"}}""", ProviderErrorKind.ServerError, true)]
    [InlineData(HttpStatusCode.ServiceUnavailable, """{"error":{"type":"overloaded_error","message":"LEAK"}}""", ProviderErrorKind.Overloaded, true)]
    [InlineData(HttpStatusCode.Found, """{"error":{"type":"overloaded_error","message":"LEAK"}}""", ProviderErrorKind.RedirectBlocked, false)]
    public async Task HttpErrorsStripAllSecretsHeadersQueryParamsAndUserTextWhilePreservingStructuredClassification(
        HttpStatusCode status, string template, ProviderErrorKind expectedKind, bool expectedRetryable)
    {
        string leak = $"active={ActiveSecret} auth=Bearer {OtherOpenAiKey} ant={OtherAnthropicKey} g={OtherGoogleKey} "
            + $"hdr=x-api-key:{OtherProfileSecret} url=https://user:pass@proxy.invalid/v1?key={OtherGoogleKey}&token=secret "
            + $"text={UserTranslationText}";
        string body = template.Replace("LEAK", JsonEncodedText.Encode(leak).ToString());
        using var handler = new MockHandler(_ =>
        {
            var resp = JsonResponse(body, status);
            resp.ReasonPhrase = $"Bearer {OtherOpenAiKey}";
            if (status == HttpStatusCode.TooManyRequests)
                resp.Headers.RetryAfter = new(TimeSpan.FromSeconds(12));
            if ((int)status is >= 300 and <= 399)
                resp.Headers.Location = new Uri($"https://evil.invalid/redirect?key={OtherGoogleKey}&token=secret");
            return resp;
        });

        var options = MakeOptions(handler);
        var postErr = await Assert.ThrowsAsync<ProviderHttpException>(() => TranslateOne(options));
        Assert.Equal(status, postErr.StatusCode);
        Assert.Equal(expectedKind, postErr.Kind);
        Assert.Equal("openai-compatible", postErr.Provider);
        Assert.Equal(expectedRetryable, TranslationRunner.CanRetry(postErr));
        Assert.Contains($"HTTP {(int)status}", postErr.Message);
        Assert.Contains("openai-compatible", postErr.Message);
        AssertContainsNoSensitiveData(postErr.ToString());

        if (status == HttpStatusCode.TooManyRequests)
        {
            Assert.Equal(TimeSpan.FromSeconds(12), postErr.RetryAfter);
            Assert.Contains("12", postErr.Message);
        }

        var listErr = await Assert.ThrowsAsync<ProviderHttpException>(() => ApiProvider.ListModels(options, default));
        Assert.Equal(status, listErr.StatusCode);
        Assert.Equal(expectedKind, listErr.Kind);
        Assert.Contains($"HTTP {(int)status}", listErr.Message);
        AssertContainsNoSensitiveData(listErr.ToString());
    }

    // Scenario 4: Nested transport exceptions including ReadAsStreamAsync/ReadAsync, SocketException, AuthenticationException, and HttpRequestError mapping
    [Fact]
    public async Task TransportAndStreamExceptionsNeverLeakSensitiveUrlsHeadersOrInnerExceptions()
    {
        string sensitiveMsg = $"Failed connecting to https://user:pass@host.invalid/?key={OtherGoogleKey} with Authorization: Bearer {OtherOpenAiKey} ({ActiveSecret})";

        // 1. Direct SocketException
        using var socketHandler = new MockHandler(_ => throw new SocketException((int)SocketError.ConnectionRefused));
        var sockErr = await Assert.ThrowsAsync<HttpRequestException>(() => TranslateOne(MakeOptions(socketHandler)));
        Assert.Null(sockErr.InnerException);
        Assert.Equal(HttpRequestError.ConnectionError, sockErr.HttpRequestError);
        Assert.True(TranslationRunner.CanRetry(sockErr));

        // 2. Direct AuthenticationException
        using var authExHandler = new MockHandler(_ => throw new AuthenticationException(sensitiveMsg, new IOException(sensitiveMsg)));
        var authErr = await Assert.ThrowsAsync<HttpRequestException>(() => TranslateOne(MakeOptions(authExHandler)));
        Assert.Equal(HttpRequestError.SecureConnectionError, authErr.HttpRequestError);
        Assert.Null(authErr.InnerException);
        AssertContainsNoSensitiveData(authErr.ToString());
        Assert.False(TranslationRunner.CanRetry(authErr));

        // 3. Faulting 2xx response stream throwing IOException with nested sensitive exception
        using var streamHandler = new MockHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new FaultingStream(new IOException(sensitiveMsg, new InvalidOperationException(sensitiveMsg))))
        });
        var streamErr = await Assert.ThrowsAsync<HttpRequestException>(() => TranslateOne(MakeOptions(streamHandler)));
        Assert.Null(streamErr.InnerException);
        AssertContainsNoSensitiveData(streamErr.ToString());
        Assert.True(TranslationRunner.CanRetry(streamErr));

        // 4. DNS NameResolutionError preserves safe DNS diagnostic without raw message/inner
        using var dnsHandler = new MockHandler(_ => throw new HttpRequestException(HttpRequestError.NameResolutionError, sensitiveMsg, new SocketException()));
        var dnsErr = await Assert.ThrowsAsync<HttpRequestException>(() => TranslateOne(MakeOptions(dnsHandler)));
        Assert.Equal(HttpRequestError.NameResolutionError, dnsErr.HttpRequestError);
        Assert.Contains("DNS", dnsErr.Message);
        Assert.Null(dnsErr.InnerException);
        AssertContainsNoSensitiveData(dnsErr.ToString());
    }

    // Scenario 5: Malformed 2xx responses, JsonException InnerException leak, malformed provider schemas, property-name & URL-encoded key echo, oversized cursor, Scout
    [Fact]
    public async Task Malformed2xxResponsesNeverLeakJsonExceptionInnerOrRawSchemaErrors()
    {
        // 1. ReadTranslationsCore must NOT attach raw JsonException as InnerException
        string malformedModelText = $"NOT_JSON Bearer {OtherOpenAiKey} {UserTranslationText}";
        var parseErr = Assert.Throws<InvalidDataException>(() => ApiProvider.ReadTranslations(malformedModelText, ["u1"]));
        Assert.Null(parseErr.InnerException);
        AssertContainsNoSensitiveData(parseErr.ToString());

        // 2. Malformed 2xx schemas across Azure, OpenAI, Anthropic, Gemini must throw clean retryable InvalidDataException
        var cases = new (string Provider, string Body)[]
        {
            ("azure", """{"error":{"message":"bad"}}"""),
            ("azure", """[{"translations":[]}]"""),
            ("openai-compatible", """[]"""),
            ("openai-compatible", """{"choices":[123]}"""),
            ("anthropic", """{"content":[{"type":123,"text":"hi"}]}"""),
            ("gemini", """{"candidates":[42]}"""),
        };
        foreach (var (provider, body) in cases)
        {
            using var handler = new MockHandler(_ => JsonResponse(body));
            var err = await Assert.ThrowsAsync<InvalidDataException>(() => TranslateOne(MakeOptions(handler, provider)));
            Assert.Null(err.InnerException);
            Assert.True(TranslationRunner.CanRetry(err));
        }

        // 3. ContainsCredential must catch active key in JSON property names AND URL-encoded form
        string encodedKey = Uri.EscapeDataString(ActiveSecret);
        foreach (string body in new[]
        {
            """{"KEY":1,"choices":[{"message":{"content":"{\"u1\":\"مرحبا\"}"}}]}""".Replace("KEY", ActiveSecret),
            """{"choices":[{"message":{"content":"KEY"}}]}""".Replace("KEY", encodedKey)
        })
        {
            using var handler = new MockHandler(_ => JsonResponse(body));
            var err = await Assert.ThrowsAsync<InvalidDataException>(() => TranslateOne(MakeOptions(handler)));
            AssertContainsNoSensitiveData(err.ToString());
        }

        // 4. Oversized ListModels pagination cursor must fail cleanly with InvalidDataException
        string hugeCursor = new('x', 4096);
        using var cursorHandler = new MockHandler(_ => JsonResponse($$"""{"models":[],"nextPageToken":"{{hugeCursor}}"}"""));
        var cursorErr = await Assert.ThrowsAsync<InvalidDataException>(() =>
            ApiProvider.ListModels(MakeOptions(cursorHandler, "gemini"), default));
        Assert.Null(cursorErr.InnerException);

        // 5. LocalizationScout must wrap JsonException into clean InvalidDataException
        var cluster = new FileSchemaCluster(
            "json:q#1", "json", "q", 1, 1, 1, 0, FileQualityVerdict.Mixed, false,
            ["q/1.json"],
            [new FieldClusterStat("/*/t", "t", FieldSemanticHint.LikelyHumanText, 1, 1, 0, ["Hello"])],
            ["/*/t"]);
        var scoutErr = Assert.Throws<InvalidDataException>(() =>
            LocalizationScout.ParseAndValidateRecommendations("{ invalid_json_with_secret: " + OtherOpenAiKey + " }", [cluster]));
        Assert.Null(scoutErr.InnerException);
        AssertContainsNoSensitiveData(scoutErr.ToString());

        // Non-object JSON array returned to LocalizationScout must also throw clean InvalidDataException
        var scoutArrayErr = Assert.Throws<InvalidDataException>(() =>
            LocalizationScout.ParseAndValidateRecommendations("[]", [cluster]));
        Assert.Null(scoutArrayErr.InnerException);
    }

    // Scenario 8: Real timeout CTS expiration -> TimeoutException (retryable, NOT OperationCanceledException) vs real user cancel -> OperationCanceledException
    [Fact]
    public async Task ProviderTimeoutThrowsTimeoutExceptionWhileUserCancelThrowsOperationCanceledException()
    {
        // 1. Real user cancellation -> OperationCanceledException
        using var cancelCts = new CancellationTokenSource();
        using var cancelHandler = new MockHandler(async (_, ct) =>
        {
            cancelCts.Cancel();
            await Task.Delay(5000, ct);
            return JsonResponse("{}");
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => TranslateOne(MakeOptions(cancelHandler), cancelCts.Token));

        // 2. Real timeout CTS expiry -> TimeoutException (NOT OperationCanceledException)
        using var slowHandler = new MockHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return JsonResponse("{}");
        });
        var realTimeoutErr = await Assert.ThrowsAsync<TimeoutException>(() =>
            TranslateOne(MakeOptions(slowHandler, timeoutOverride: TimeSpan.FromMilliseconds(50))));
        Assert.IsNotAssignableFrom<OperationCanceledException>(realTimeoutErr);
        Assert.True(TranslationRunner.CanRetry(realTimeoutErr));

        // 3. Direct TimeoutException from transport -> sanitized TimeoutException
        using var timeoutHandler = new MockHandler(_ => throw new TimeoutException($"Timed out calling https://host/?key={OtherGoogleKey}"));
        var timeoutErr = await Assert.ThrowsAsync<TimeoutException>(() => TranslateOne(MakeOptions(timeoutHandler)));
        Assert.IsNotAssignableFrom<OperationCanceledException>(timeoutErr);
        AssertContainsNoSensitiveData(timeoutErr.ToString());
        Assert.True(TranslationRunner.CanRetry(timeoutErr));
    }

    // Scenarios 7, 9, 10: Team persistence, logs, CR/LF injection, outbound responseError isolation, Retry-After cooldown, supervisor fallback, and ProjectStore.Backup sanitization
    [Fact]
    public async Task TeamLogsDatabaseOutboundPromptAndBackupsSanitizeErrorsAndPreserveDiagnostics()
    {
        using var ws = new TempWorkspace();
        string sourceFile = ws.PathOf("dialogue.json");
        File.WriteAllText(sourceFile, JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["line1"] = UserTranslationText,
            ["line2"] = "Second line for testing."
        }));
        using var store = ProjectStore.Create(ws.PathOf("proj"), "SanitizeTeam", sourceFile);
        new ProjectService(store).Scan();
        var team = new TranslationTeam(store);
        var primary = new ProviderOptions("openai-compatible", "worker-model", ActiveSecret, Origin + "/v1");
        var profiles = new Dictionary<string, ProviderOptions>
        {
            ["alt"] = new("anthropic", "alt-model", OtherProfileSecret, "https://alt.invalid/v1")
        };
        var plan = team.Capture(store.Units(), primary, new(Workers: 1, BatchSize: 2, FastMode: false), profiles);

        int calls = 0;
        var seenResponseErrors = new List<string>();
        await Assert.ThrowsAsync<HttpRequestException>(() => team.Run(plan, primary, null, send: (req, _) =>
        {
            calls++;
            using var reqDoc = JsonDocument.Parse(req.Data);
            if (reqDoc.RootElement.TryGetProperty("responseError", out var re) && re.ValueKind == JsonValueKind.String)
                seenResponseErrors.Add(re.GetString()!);

            if (calls == 1)
            {
                throw new HttpRequestException(
                    $"HTTP 503 upstream failed Authorization: Bearer {OtherOpenAiKey}\r\n[FAKE-LOG] active={ActiveSecret} alt={OtherProfileSecret} ?key={OtherGoogleKey} jwt={SyntheticJwt}",
                    null, HttpStatusCode.ServiceUnavailable);
            }
            throw new HttpRequestException(
                $"HTTP 401 invalid x-api-key: {OtherAnthropicKey} url=https://u:p@host.invalid/?token=secret",
                null, HttpStatusCode.Unauthorized);
        }, profiles: profiles));

        // Outbound prompt on retry #2 MUST NOT forward previous HTTP/transport error in responseError
        Assert.Empty(seenResponseErrors);

        // Log integrity: single-line entries (CR/LF collapsed), no forged log line, no leaked secrets
        string log = File.ReadAllText(team.LogPath);
        string[] lines = File.ReadAllLines(team.LogPath);
        Assert.All(lines, line =>
        {
            Assert.StartsWith("[20", line);
            Assert.False(line.TrimStart().StartsWith("[FAKE-LOG]", StringComparison.Ordinal));
        });
        AssertContainsNoSensitiveData(log);

        var dbErrors = store.Query("SELECT error FROM team_batches WHERE error <> ''", r => r.GetString(0));
        Assert.NotEmpty(dbErrors);
        foreach (string dbErr in dbErrors)
            AssertContainsNoSensitiveData(dbErr);

        // ProjectStore.Backup(..., includeSecrets: false) scrubs pre-existing dirty error columns
        // (including reviews_json reason fields) without mutating the live source database
        string dirtyError = $"Dirty HTTP 500 Authorization: Bearer {OtherOpenAiKey} ?key={OtherGoogleKey} ant={OtherAnthropicKey}";
        string dirtyReviews = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["u1"] = new { ok = false, reason = dirtyError, suggestion = "" }
        });
        store.Execute("UPDATE team_batches SET error=$e, reviews_json=$r WHERE run_id=$id",
            ("$e", dirtyError), ("$r", dirtyReviews), ("$id", plan.Id));
        store.Execute("UPDATE team_runs SET supervisor_error=$e, pause_reason=$e WHERE id=$id",
            ("$e", dirtyError), ("$id", plan.Id));
        store.Execute("INSERT INTO team_notes(run_id,batch_id,unit_id,source,draft,suggestion,issue) VALUES($r,1,'u1','s','d','', $e)",
            ("$r", plan.Id), ("$e", dirtyError));

        string backupDir = ws.PathOf("clean-backup");
        store.Backup(backupDir, includeSecrets: false);

        // Source DB remains untouched
        Assert.Equal(dirtyError, store.Query("SELECT supervisor_error FROM team_runs WHERE id=$id", r => r.GetString(0), ("$id", plan.Id)).Single());

        // Backup raw DB bytes and columns must NOT contain any leaked secret
        foreach (string file in Directory.GetFiles(backupDir))
        {
            byte[] rawBytes = File.ReadAllBytes(file);
            Assert.True(rawBytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(OtherOpenAiKey)) < 0);
            Assert.True(rawBytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(OtherAnthropicKey)) < 0);
            Assert.True(rawBytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(OtherGoogleKey)) < 0);
        }
        using var backupStore = new ProjectStore(backupDir);
        string backedUpSupErr = backupStore.Query("SELECT supervisor_error FROM team_runs WHERE id=$id", r => r.GetString(0), ("$id", plan.Id)).Single();
        string backedUpReviews = backupStore.Query("SELECT reviews_json FROM team_batches WHERE run_id=$id", r => r.GetString(0), ("$id", plan.Id)).Single();
        Assert.Contains("HTTP 500", backedUpSupErr);
        AssertContainsNoSensitiveData(backedUpSupErr);
        AssertContainsNoSensitiveData(backedUpReviews);
        // reviews_json must remain valid JSON after backup sanitization
        using var parsedBackupReviews = JsonDocument.Parse(backedUpReviews);
        Assert.Equal(JsonValueKind.Object, parsedBackupReviews.RootElement.ValueKind);
    }

    // Scenario 5b + 9: Malformed reviewer & supervisor JSON in Team + ScoutLoreOnlyAsync / PreviewSampleAsync never leak raw JsonException
    [Fact]
    public async Task MalformedTeamSupervisorReviewerAndPreviewJsonNeverLeakRawJsonException()
    {
        using var ws = new TempWorkspace();
        string sourceFile = ws.PathOf("ui.json");
        File.WriteAllText(sourceFile, """{"k1":"Play"}""");
        using var store = ProjectStore.Create(ws.PathOf("proj-rev"), "RevTest", sourceFile);
        new ProjectService(store).Scan();
        var team = new TranslationTeam(store);
        var opts = new ProviderOptions("openai-compatible", "m", ActiveSecret, Origin + "/v1");
        var plan = team.Capture(store.Units(), opts, new(Workers: 1, BatchSize: 1, FastMode: false));

        await team.Run(plan, opts, null, send: (req, _) =>
        {
            if (req.Role == "translator")
                return Task.FromResult("""{"1":"لعب"}""");
            return Task.FromResult($"{{ invalid_token: \"{OtherOpenAiKey}\" }}");
        });

        string log = File.ReadAllText(team.LogPath);
        AssertContainsNoSensitiveData(log);
        Assert.DoesNotContain("JsonException", log);
        var notes = team.Notes(plan);
        Assert.NotEmpty(notes);
        foreach (var note in notes)
        {
            AssertContainsNoSensitiveData(note.Issue);
            Assert.DoesNotContain("invalid_token", note.Issue);
        }

        // ScoutLoreOnlyAsync malformed supervisor JSON -> clean InvalidDataException with null InnerException
        var loreErr = await Assert.ThrowsAsync<InvalidDataException>(() =>
            team.ScoutLoreOnlyAsync(store.Units(), opts, new(),
                send: (_, _) => Task.FromResult(new StructuredResponse($"{{ bad_lore: \"{OtherAnthropicKey}\" }}", new TokenUsage()))));
        Assert.Null(loreErr.InnerException);
        AssertContainsNoSensitiveData(loreErr.ToString());
    }

    // Scenario 7 + 12: TranslationRunner.Run Retry-After retry & multi-provider compatibility (remote + local Ollama/LM Studio)
    [Fact]
    public async Task TranslationRunnerHonorsRetryAfterAndSupportsRemoteAndLocalProvidersCleanly()
    {
        using var ws = new TempWorkspace();
        string sourceFile = ws.PathOf("game.json");
        File.WriteAllText(sourceFile, """{"start":"Start"}""");
        using var store = ProjectStore.Create(ws.PathOf("runner-proj"), "RunnerTest", sourceFile);
        new ProjectService(store).Scan();

        // 1. 429 with Retry-After + sensitive body -> retries once and succeeds!
        int attempts = 0;
        using var retryHandler = new MockHandler(_ =>
        {
            attempts++;
            if (attempts == 1)
            {
                var resp = JsonResponse(JsonSerializer.Serialize(new { error = new { code = "rate_limit_exceeded", message = $"Bearer {OtherOpenAiKey}" } }), HttpStatusCode.TooManyRequests);
                resp.Headers.RetryAfter = new(TimeSpan.FromMilliseconds(50));
                return resp;
            }
            return JsonResponse("""{"choices":[{"message":{"content":"{\"1\":\"ابدأ\"}"}}]}""");
        });
        var retryOpts = MakeOptions(retryHandler) with { BatchSize = 5, MaxRequests = 10 };
        await new TranslationRunner(store).Run(retryOpts);
        Assert.Equal(2, attempts);
        Assert.Equal("ابدأ", Assert.Single(store.Units()).Target);

        // 2. Local presets (Ollama & LM Studio) error handling without API key
        foreach (var preset in LocalLlmPresets.All)
        {
            using var localErrHandler = new MockHandler(_ =>
                JsonResponse(JsonSerializer.Serialize(new { error = new { message = $"upstream Bearer {OtherOpenAiKey} ?key={OtherGoogleKey}" } }), HttpStatusCode.ServiceUnavailable));
            var localOpts = LocalLlmPresets.ToProviderOptions(preset, "qwen2.5:7b") with { Transport = localErrHandler };
            var localErr = await Assert.ThrowsAsync<ProviderHttpException>(() => TranslateOne(localOpts));
            Assert.Equal(HttpStatusCode.ServiceUnavailable, localErr.StatusCode);
            Assert.Equal(ProviderErrorKind.Overloaded, localErr.Kind);
            AssertContainsNoSensitiveData(localErr.ToString());
        }
    }

    // Scenario 11: CLI & WPF user-facing sanitizer preserves benign local diagnostics while scrubbing secrets and JsonException
    [Fact]
    public async Task UserFacingSanitizerAndCliPreserveBenignErrorsWhileRedactingSecrets()
    {
        // Benign multi-line local application messages and ordinary English prose containing "basic" are preserved intact
        string benign = "تعذّر فتح الملف.\nتأكد من إغلاق اللعبة ثم أعد المحاولة.";
        Assert.Equal(benign, ProviderErrorSanitizer.SanitizeUserFacing(new InvalidOperationException(benign)));
        Assert.Equal("Basic settings are missing.",
            ProviderErrorSanitizer.SanitizeUserFacing(new InvalidOperationException("Basic settings are missing.")));
        Assert.Equal("Keep basic formatting intact.",
            ProviderErrorSanitizer.SanitizeText("Keep basic formatting intact."));

        // Real Basic credentials, Authorization: Basic header, and single-token URL userinfo ARE redacted
        string basicCreds = ProviderErrorSanitizer.SanitizeText("Failed Basic dXNlcjpwYXNz and Authorization: Basic secretword at https://my-secret-token@host.invalid/v1");
        Assert.DoesNotContain("dXNlcjpwYXNz", basicCreds);
        Assert.DoesNotContain("secretword", basicCreds);
        Assert.DoesNotContain("my-secret-token", basicCreds);
        Assert.Contains("[REDACTED]", basicCreds);

        // Secret-bearing message is redacted
        string secretMsg = $"Auth failed: Authorization: Bearer {OtherOpenAiKey} url=https://u:p@h/?key={OtherGoogleKey}";
        string cleaned = ProviderErrorSanitizer.SanitizeUserFacing(new HttpRequestException(secretMsg));
        AssertContainsNoSensitiveData(cleaned);
        Assert.Contains("[REDACTED]", cleaned);

        // Raw JsonException is replaced cleanly
        var jsonEx = Assert.ThrowsAny<JsonException>(() => JsonDocument.Parse("INVALID_" + OtherOpenAiKey));
        string cleanedJson = ProviderErrorSanitizer.SanitizeUserFacing(jsonEx);
        AssertContainsNoSensitiveData(cleanedJson);
        Assert.DoesNotContain("INVALID_", cleanedJson);

        // End-to-end CLI invocation against loopback returning 401 with sensitive body -> exit code 1, sanitized stderr
        using var ws = new TempWorkspace();
        string gameFile = ws.PathOf("cli.json");
        File.WriteAllText(gameFile, """{"k1":"Hello world"}""");
        string projDir = ws.PathOf("cli-proj");
        using (var store = ProjectStore.Create(projDir, "CliTest", gameFile))
            new ProjectService(store).Scan();

        string buildConfig = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        string cliDll = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Locara.Cli", "bin", buildConfig, "net10.0", "Locara.Cli.dll"));
        Assert.True(File.Exists(cliDll), $"Expected CLI assembly at {cliDll}");
        string runtimeRoot = Directory.GetParent(Directory.GetParent(Directory.GetParent(
            Path.GetDirectoryName(typeof(object).Assembly.Location)!)!.FullName)!.FullName)!.FullName;
        string dotnetHost = Path.Combine(runtimeRoot, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        Assert.True(File.Exists(dotnetHost), $"Expected dotnet host at {dotnetHost}");

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        string baseUrl = $"http://127.0.0.1:{port}/v1";
        using var serverCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var serverTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(serverCts.Token);
            using var stream = client.GetStream();
            byte[] buf = new byte[4096];
            _ = await stream.ReadAsync(buf, serverCts.Token);
            string body = JsonSerializer.Serialize(new { error = new { code = "invalid_api_key", message = $"leaked {ActiveSecret} Bearer {OtherOpenAiKey} {UserTranslationText}" } });
            byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
            string headers = $"HTTP/1.1 401 Unauthorized\r\nContent-Type: application/json\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(headers), serverCts.Token);
            await stream.WriteAsync(bodyBytes, serverCts.Token);
        });

        var psi = new ProcessStartInfo
        {
            FileName = dotnetHost,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add(cliDll);
        psi.ArgumentList.Add("translate");
        psi.ArgumentList.Add(projDir);
        psi.ArgumentList.Add("openai-compatible");
        psi.ArgumentList.Add("fixture-model");
        psi.ArgumentList.Add(baseUrl);
        psi.Environment["LOCARA_API_KEY"] = ActiveSecret;
        psi.Environment["LOCARA_API_PROVIDER"] = "openai-compatible";
        psi.Environment["LOCARA_API_ORIGIN"] = $"http://127.0.0.1:{port}";

        using var proc = Process.Start(psi)!;
        string stderr = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync(serverCts.Token);
        await serverTask;

        Assert.Equal(1, proc.ExitCode);
        Assert.Contains("HTTP 401", stderr);
        AssertContainsNoSensitiveData(stderr);
    }
}
