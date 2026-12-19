using System.ComponentModel;
using System.Net;
using System.Text;
using System.Text.Json;
using Locara.Core;
using Locara.Desktop;
using Xunit;

namespace Locara.Checks;

public sealed class ProviderCredentialTests
{
    // Synthetic credentials and in-memory transport only. Never open the Windows vault.
    private const string Secret = "synthetic-credential-A";
    private const string Other = "synthetic-credential-B";
    private const string Profile = "profile-one";
    private const string Origin = "https://localhost:8443";
    private static ProviderOptions Connection => new("openai-compatible", "fixture", "", Origin + "/v1");

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(respond(request));
        }
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static Task<Dictionary<string, string>> Translate(ProviderOptions options) =>
        new ApiProvider(options).Translate([new Unit { Id = "u1", Source = "Start" }], new Dictionary<string, string>(), default);

    private static ProviderOptions Load(ProviderOptions options, Dictionary<string, string> vault, string profile = Profile) =>
        options with { ApiKey = ProviderCredentialScope.Read(options, profile, name => vault.GetValueOrDefault(name, "")) };

    [Theory]
    [InlineData("openai-compatible", "https://elsewhere.invalid:8443/v1")]
    [InlineData("openai-compatible", "https://localhost:8444/v1")]
    [InlineData("openai-compatible", "http://localhost:8443/v1")]
    [InlineData("anthropic", Origin + "/v1")]
    public async Task ChangedDestinationDoesNotLoadOrForwardKeyEvenOnRecordCopy(string provider, string url)
    {
        var vault = new Dictionary<string, string> { [ProviderCredentialScope.Target(Connection, Profile)] = Secret };
        using var handler = new Handler(request =>
        {
            Assert.Null(request.Headers.Authorization);
            Assert.False(request.Headers.Contains("x-api-key"));
            Assert.DoesNotContain(Secret, request.ToString());
            return Json("""{"data":[]}""");
        });
        var destination = new ProviderOptions(provider, "fixture", "", url) { Transport = handler };
        var changed = Load(destination, vault);
        Assert.Empty(changed.ApiKey);
        await ApiProvider.ListModels(changed, default);

        var stale = Load(Connection, vault) with { Provider = provider, BaseUrl = url, Transport = handler };
        await Assert.ThrowsAsync<ArgumentException>(() => ApiProvider.ListModels(stale, default));
        Assert.Throws<ArgumentException>(() => new ApiProvider(stale));
        Assert.Throws<ArgumentException>(() => ProviderCredentialScope.Target(stale, Profile));
        Assert.Equal(1, handler.Calls);

        vault[ProviderCredentialScope.Target(destination, Profile)] = Other;
        Assert.Equal(Other, Load(destination, vault).ApiKey);
        Assert.Equal(Secret, Load(Connection, vault).ApiKey);
    }

    [Fact]
    public void LoadingIntoACopiedKeylessTemplateBindsTheActualDestination()
    {
        var changed = Connection with { BaseUrl = "https://new.invalid" };
        var vault = new Dictionary<string, string> { [ProviderCredentialScope.Target(changed, Profile)] = Secret };
        var loaded = Load(changed, vault);
        Assert.Equal(Secret, loaded.ApiKey);
        Assert.Equal("new.invalid", ApiProvider.ResolveEndpoint(loaded).Host);
        Assert.Throws<ArgumentException>(() => ApiProvider.ResolveEndpoint(loaded with { BaseUrl = Connection.BaseUrl }));
    }

    [Fact]
    public async Task PaginationKeepsTheSameAuthorizedOriginAndEncodesTheCursor()
    {
        const string cursor = "https://elsewhere.invalid/?a=1&b=2";
        var requests = new List<Uri>();
        using var handler = new Handler(request =>
        {
            requests.Add(request.RequestUri!);
            Assert.Equal(Secret, Assert.Single(request.Headers.GetValues("x-goog-api-key")));
            return requests.Count == 1
                ? Json(JsonSerializer.Serialize(new { models = Array.Empty<string>(), nextPageToken = cursor }))
                : Json("""{"models":[]}""");
        });
        await ApiProvider.ListModels(new("gemini", "m", Secret) { Transport = handler }, default);
        Assert.Equal(2, requests.Count);
        Assert.Equal("?pageToken=" + Uri.EscapeDataString(cursor), requests[1].Query);
        Assert.All(requests, uri =>
        {
            Assert.Equal("generativelanguage.googleapis.com", uri.Host);
            Assert.DoesNotContain(Secret, uri.AbsoluteUri);
        });
    }

    [Fact]
    public void ScopeUsesProfileProviderCanonicalHostAndEffectivePort()
    {
        var initial = new ProviderOptions("gemini", "m", "");
        var vault = new Dictionary<string, string> { [ProviderCredentialScope.Target(initial, Profile)] = Secret };
        var same = new ProviderOptions("GEMINI", "other", "", "https://GENERATIVELANGUAGE.googleapis.com:443/v1");
        Assert.Equal(Secret, Load(same, vault).ApiKey);
        Assert.Empty(Load(same, vault, "another-profile").ApiKey);
        Assert.Empty(Load(new("gemini", "m", "", "https://generativelanguage.googleapis.com.other.invalid"), vault).ApiKey);
        Assert.Empty(Load(new("gemini", "m", "", "https://generativelanguage.googleapis.com:444"), vault).ApiKey);
    }

    [Theory]
    [InlineData("Locara")]
    [InlineData("Locara2")]
    public void LegacyLookupIgnoresUnboundProfileAndRetainsExactEndpointOnly(string prefix)
    {
        string profileOnly = prefix + "/Profile/" + Identity.Hash(Encoding.UTF8.GetBytes(Profile));
        var vault = new Dictionary<string, string> { [profileOnly] = Other };
        Assert.Empty(Load(Connection, vault).ApiKey);
        string endpoint = prefix + "/Provider/" + Identity.Hash(Encoding.UTF8.GetBytes("openai-compatible\n" + Origin + "/v1"));
        vault[endpoint] = Secret;
        Assert.Equal(Secret, Load(Connection, vault).ApiKey);
        Assert.Empty(Load(new("openai-compatible", "m", "", Origin + "/v2"), vault).ApiKey);
        Assert.Empty(Load(new("openai-compatible", "m", "", "https://localhost:8444/v1"), vault).ApiKey);
        Assert.Empty(Load(new("anthropic", "m", "", Connection.BaseUrl), vault).ApiKey);
        Assert.Equal(Other, vault[profileOnly]);
        Assert.Equal(2, vault.Count);
    }

    [Fact]
    public void CliCredentialsRequireIndependentProviderAndOrigin()
    {
        Assert.Throws<ArgumentException>(() => ProviderCredentialScope.FromSession(Connection, Secret, null, null));
        Assert.Throws<ArgumentException>(() => ProviderCredentialScope.FromSession(Connection, Secret, "deepseek", Origin));
        foreach (string origin in new[] { "https://other.invalid:8443", "http://localhost:8443", "https://localhost:8444", Origin + "/path" })
            Assert.Throws<ArgumentException>(() => ProviderCredentialScope.FromSession(Connection, Secret, Connection.Provider, origin));
        Assert.Equal(Secret, ProviderCredentialScope.FromSession(Connection, Secret, Connection.Provider, Origin).ApiKey);
        Assert.Empty(ProviderCredentialScope.FromSession(Connection, null, null, null).ApiKey);
    }

    [Theory]
    [InlineData("gemini", null, "generativelanguage.googleapis.com", "x-goog-api-key")]
    [InlineData("anthropic", null, "api.anthropic.com", "x-api-key")]
    [InlineData("azure", null, "api.cognitive.microsofttranslator.com", "Ocp-Apim-Subscription-Key")]
    [InlineData("deepseek", null, "api.deepseek.com", "Authorization")]
    [InlineData("openai-compatible", Origin + "/v1", "localhost", "Authorization")]
    public async Task AuthorizedProviderUsesOnlyItsHeader(string provider, string? url, string host, string header)
    {
        var options = new ProviderOptions(provider, "fixture", "", url, Region: "westus");
        var vault = new Dictionary<string, string> { [ProviderCredentialScope.Target(options, Profile)] = Secret };
        using var handler = new Handler(request =>
        {
            Assert.Equal(host, request.RequestUri!.Host);
            Assert.DoesNotContain(Secret, request.RequestUri.AbsoluteUri);
            Assert.Equal(header == "Authorization" ? "Bearer " + Secret : Secret, Assert.Single(request.Headers.GetValues(header)));
            Assert.Single(request.Headers, pair => pair.Value.Any(value => value.Contains(Secret, StringComparison.Ordinal)));
            if (request.Method == HttpMethod.Get)
                return Json(provider == "gemini" ? """{"models":[]}""" : """{"data":[]}""");
            return Json(provider switch
            {
                "gemini" => """{"candidates":[{"content":{"parts":[{"text":"{\"u1\":\"ابدأ\"}"}]}}]}""",
                "anthropic" => """{"content":[{"type":"text","text":"{\"u1\":\"ابدأ\"}"}]}""",
                "azure" => """[{"translations":[{"text":"ابدأ"}]}]""",
                _ => """{"choices":[{"message":{"content":"{\"u1\":\"ابدأ\"}"}}]}"""
            });
        });
        var authorized = Load(options, vault) with { Model = "other", Transport = handler };
        Assert.Equal("ابدأ", (await Translate(authorized))["u1"]);
        await ApiProvider.ListModels(authorized, default);
        Assert.Equal(provider == "azure" ? 1 : 2, handler.Calls);
    }

    [Theory]
    [InlineData("http://127.0.0.1:11434/v1")]
    [InlineData("http://localhost:1234/v1")]
    public async Task LocalProvidersWorkWithoutKeys(string url)
    {
        using var handler = new Handler(request =>
        {
            Assert.Null(request.Headers.Authorization);
            return request.Method == HttpMethod.Get ? Json("""{"data":[{"id":"local"}]}""")
                : Json("""{"choices":[{"message":{"content":"{\"u1\":\"ابدأ\"}"}}]}""");
        });
        var local = new ProviderOptions("openai-compatible", "local", "", url) { Transport = handler };
        Assert.Equal("local", Assert.Single(await ApiProvider.ListModels(local, default)));
        Assert.Equal("ابدأ", (await Translate(local))["u1"]);
        Assert.Equal(2, handler.Calls);
    }

    [Theory]
    [InlineData("openai-compatible", HttpStatusCode.Found)]
    [InlineData("gemini", HttpStatusCode.TemporaryRedirect)]
    [InlineData("anthropic", HttpStatusCode.PermanentRedirect)]
    public async Task RedirectsAreTerminalForBothModelsAndTranslation(string provider, HttpStatusCode status)
    {
        using var production = ApiProvider.CreateHandler();
        Assert.False(production.AllowAutoRedirect);
        Assert.False(production.UseCookies);
        using var handler = new Handler(request =>
        {
            Assert.Equal("localhost", request.RequestUri!.Host);
            var redirect = Json(Secret, status);
            redirect.Headers.Location = new Uri("https://elsewhere.invalid/next");
            return redirect;
        });
        var options = new ProviderOptions(provider, "m", Secret, Origin) { Transport = handler };
        var get = await Assert.ThrowsAsync<ProviderHttpException>(() => ApiProvider.ListModels(options, default));
        var post = await Assert.ThrowsAsync<ProviderHttpException>(() => Translate(options));
        Assert.Equal(status, get.StatusCode);
        Assert.Equal(status, post.StatusCode);
        Assert.DoesNotContain(Secret, get.ToString() + post);
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task ReflectedKeysCannotBecomeModelIdsPaginationTokensOrRefusals()
    {
        string escaped = Secret.Replace("-", @"\u002D");
        foreach (string body in new[]
        {
            """{"data":[{"id":"VALUE"}]}""",
            """{"models":[],"nextPageToken":"VALUE"}""",
            """{"choices":[{"message":{"refusal":"Bearer VALUE"}}]}"""
        })
        {
            using var handler = new Handler(_ => Json(body.Replace("VALUE", escaped)));
            var options = new ProviderOptions(body.Contains("models") ? "gemini" : "openai-compatible", "m", Secret, Origin)
                { Transport = handler };
            var error = body.Contains("choices")
                ? await Assert.ThrowsAsync<InvalidDataException>(() => Translate(options))
                : await Assert.ThrowsAsync<InvalidDataException>(() => ApiProvider.ListModels(options, default));
            Assert.DoesNotContain(Secret, error.ToString());
            Assert.Equal(1, handler.Calls);
        }
    }

    [Fact]
    public async Task ShortTokenMustMatchAWholeWord()
    {
        using var handler = new Handler(_ => Json("""{"data":[{"id":"Thinking"}]}"""));
        Assert.Equal("Thinking", Assert.Single(await ApiProvider.ListModels(Connection with { ApiKey = "k", Transport = handler }, default)));
        using var echo = new Handler(_ => Json("""{"data":[{"id":"Bearer k"}]}"""));
        await Assert.ThrowsAsync<InvalidDataException>(() => ApiProvider.ListModels(Connection with { ApiKey = "k", Transport = echo }, default));
    }

    [Fact]
    public async Task CredentialsStayOutOfUrlsExceptionsAndSerializedDiagnostics()
    {
        var options = Connection with { ApiKey = Secret };
        Assert.DoesNotContain(Secret, options.ToString() + JsonSerializer.Serialize(options) + TranslationRunner.Connection(options));
        foreach (var url in new[] { Origin + "/?key=" + Secret, "https://" + Secret + "@localhost:8443", Origin + "/" + Secret })
        {
            var invalid = new ProviderOptions("gemini", "m", Secret, url);
            var error = Assert.Throws<ArgumentException>(() => ApiProvider.ResolveEndpoint(invalid));
            Assert.DoesNotContain(Secret, error.ToString());
        }
        using var handler = new Handler(_ => throw new HttpRequestException(HttpRequestError.ConnectionError, Secret, new IOException(Secret)));
        var failure = await Assert.ThrowsAsync<HttpRequestException>(() => Translate(options with { Transport = handler }));
        Assert.DoesNotContain(Secret, failure.ToString());
        Assert.True(TranslationRunner.CanRetry(failure));
        using var limit = new Handler(_ =>
        {
            var response = Json(Secret, HttpStatusCode.TooManyRequests);
            response.ReasonPhrase = Secret;
            response.Headers.RetryAfter = new(TimeSpan.FromSeconds(7));
            return response;
        });
        var throttled = await Assert.ThrowsAsync<ProviderHttpException>(() => Translate(options with { Transport = limit }));
        Assert.DoesNotContain(Secret, throttled.ToString());
        Assert.Equal(TimeSpan.FromSeconds(7), throttled.RetryAfter);
    }

    [Fact]
    public async Task SupervisorRetriesAndFallbackKeepIndependentKeysOutOfTeamLogs()
    {
        using var ws = new TempWorkspace();
        string path = ws.PathOf("ui.json");
        File.WriteAllText(path, JsonSerializer.Serialize(Enumerable.Range(1, 12)
            .ToDictionary(i => $"item{i}", i => $"Welcome back, traveler {i}!")));
        using var store = ProjectStore.Create(ws.PathOf("project"), "Synthetic", path);
        new ProjectService(store).Scan();
        var team = new TranslationTeam(store);
        var calls = new List<string>();
        using var handler = new Handler(request =>
        {
            string host = request.RequestUri!.Host;
            calls.Add(host);
            if (host == "supervisor.invalid")
            {
                Assert.Equal(Secret, Assert.Single(request.Headers.GetValues("x-api-key")));
                Assert.Null(request.Headers.Authorization);
                return Json(Secret, HttpStatusCode.ServiceUnavailable);
            }
            Assert.Equal("worker.invalid", host);
            Assert.Equal("Bearer " + Other, request.Headers.Authorization?.ToString());
            Assert.False(request.Headers.Contains("x-api-key"));
            return Json(Other, HttpStatusCode.Unauthorized);
        });
        var worker = new ProviderOptions("openai-compatible", "worker", Other, "https://worker.invalid") { Transport = handler };
        var profiles = new Dictionary<string, ProviderOptions>
        {
            ["scout"] = new("anthropic", "scout", Secret, "https://supervisor.invalid") { Transport = handler }
        };
        var plan = team.Capture(store.Units(), worker, new(Workers: 1, SupervisorProfile: "scout"), profiles);
        var failure = await Assert.ThrowsAnyAsync<HttpRequestException>(() => team.Run(plan, worker, null, profiles: profiles));
        Assert.Equal(HttpStatusCode.Unauthorized, failure.StatusCode);
        Assert.Equal(["supervisor.invalid", "supervisor.invalid", "supervisor.invalid", "worker.invalid"], calls);
        string log = File.ReadAllText(team.LogPath);
        Assert.Contains("Supervisor fallback", log);
        Assert.Contains("HTTP 401", log);
        var errors = store.Query("SELECT error FROM team_batches WHERE error <> ''", row => row.GetString(0));
        Assert.Contains("HTTP 401", Assert.Single(errors));
        string diagnostics = log + string.Join("", errors) + failure + JsonSerializer.Serialize(team.Notes(plan));
        Assert.DoesNotContain(Secret, diagnostics);
        Assert.DoesNotContain(Other, diagnostics);
    }

    // --- RC2 Credential Lifecycle Regression Suite (12 Scenarios, In-Memory Fake Vault Only) ---

    private sealed class FakeCredentialVault
    {
        public Dictionary<string, string> Store { get; } = new(StringComparer.Ordinal);
        public List<string> DeletedTargets { get; } = [];
        public Func<string, bool>? FailDeleteWhen { get; set; }

        public string Read(string target) => Store.GetValueOrDefault(target, "");

        public void Write(ProviderOptions options, string? profileId) =>
            Store[ProviderCredentialScope.Target(options, profileId)] = options.ApiKey;

        public void DeleteTarget(string target)
        {
            if (FailDeleteWhen?.Invoke(target) == true)
                throw new Win32Exception(5, "Synthetic credential store access denied");
            DeletedTargets.Add(target);
            Store.Remove(target);
        }

        public void SeedV2(ProviderOptions options, string profileId, string secret = Secret) =>
            Store[ProviderCredentialScope.Target(options, profileId)] = secret;

        public void SeedLegacy(ProviderOptions options, string secret = Secret)
        {
            Store[ProviderCredentialScope.LegacyTarget(options, "Locara")] = secret;
            Store[ProviderCredentialScope.LegacyTarget(options, "Locara2")] = secret;
        }
    }

    private sealed class FakeProfilesDisk
    {
        public List<SavedProviderProfile> Snapshot { get; private set; } = [];
        public bool FailNextPersist { get; set; }
        public int PersistCalls { get; private set; }

        public bool Persist(List<SavedProviderProfile> current)
        {
            PersistCalls++;
            if (FailNextPersist) return false;
            Snapshot = [.. current];
            return true;
        }
    }

    [Fact]
    public void DisableKeepApiKey_UnchangedConnection_DeletesV2AndUnsharedLegacyAndSetsRememberKeyFalse()
    {
        var vault = new FakeCredentialVault();
        var disk = new FakeProfilesDisk();
        var opts = new ProviderOptions("openai-compatible", "gpt-4o", "", "https://api.example.invalid/v1");
        var profile = new SavedProviderProfile("p1", "Primary", opts.Provider, opts.Model, opts.BaseUrl, "", RememberKey: true);
        var profiles = new List<SavedProviderProfile> { profile };
        vault.SeedV2(opts, "p1", Secret);
        vault.SeedLegacy(opts, Secret);

        bool saved = ProviderCredentialLifecycle.SaveProfile(
            profiles, "p1", profile, opts with { ApiKey = "session-only-key" }, "session-only-key",
            requestedKeepKey: false,
            persistProfiles: () => disk.Persist(profiles),
            writeCredential: vault.Write,
            deleteTarget: vault.DeleteTarget,
            out bool effectiveKeepKey);

        Assert.True(saved);
        Assert.False(effectiveKeepKey);
        Assert.Equal(false, profiles[0].RememberKey);
        Assert.Equal(false, Assert.Single(disk.Snapshot).RememberKey);
        Assert.Empty(vault.Store);
        Assert.Empty(ProviderCredentialLifecycle.ReadSavedKey(opts, profiles[0], vault.Read));
    }

    [Fact]
    public void DisableKeepApiKey_WithChangedBaseUrl_DeletesBothPreviousAndEditedTargets()
    {
        var vault = new FakeCredentialVault();
        var disk = new FakeProfilesDisk();
        var oldOpts = new ProviderOptions("openai-compatible", "m1", "", "https://old.example.invalid/v1");
        var newOpts = new ProviderOptions("openai-compatible", "m1", "", "https://new.example.invalid/v1");
        var savedProfile = new SavedProviderProfile("p1", "Primary", oldOpts.Provider, oldOpts.Model, oldOpts.BaseUrl, "", RememberKey: true);
        var updatedProfile = savedProfile with { BaseUrl = newOpts.BaseUrl };
        var profiles = new List<SavedProviderProfile> { savedProfile };
        vault.SeedV2(oldOpts, "p1", Secret);
        vault.SeedLegacy(oldOpts, Secret);
        vault.SeedV2(newOpts, "p1", Other);
        vault.SeedLegacy(newOpts, Other);

        bool saved = ProviderCredentialLifecycle.SaveProfile(
            profiles, "p1", updatedProfile, newOpts, "", requestedKeepKey: false,
            () => disk.Persist(profiles), vault.Write, vault.DeleteTarget, out bool effectiveKeepKey);

        Assert.True(saved);
        Assert.False(effectiveKeepKey);
        Assert.Equal(false, profiles[0].RememberKey);
        Assert.Empty(vault.Store);
    }

    [Fact]
    public void DisableKeepApiKey_WithChangedProvider_DeletesBothPreviousAndEditedTargets()
    {
        var vault = new FakeCredentialVault();
        var disk = new FakeProfilesDisk();
        var oldOpts = new ProviderOptions("gemini", "gemini-2.5-pro", "");
        var newOpts = new ProviderOptions("anthropic", "claude-sonnet-4-5", "");
        var savedProfile = new SavedProviderProfile("p1", "Primary", oldOpts.Provider, oldOpts.Model, null, "", RememberKey: true);
        var updatedProfile = savedProfile with { Provider = newOpts.Provider, Model = newOpts.Model };
        var profiles = new List<SavedProviderProfile> { savedProfile };
        vault.SeedV2(oldOpts, "p1", Secret);
        vault.SeedLegacy(oldOpts, Secret);
        vault.SeedV2(newOpts, "p1", Other);
        vault.SeedLegacy(newOpts, Other);

        bool saved = ProviderCredentialLifecycle.SaveProfile(
            profiles, "p1", updatedProfile, newOpts, "", requestedKeepKey: false,
            () => disk.Persist(profiles), vault.Write, vault.DeleteTarget, out bool effectiveKeepKey);

        Assert.True(saved);
        Assert.False(effectiveKeepKey);
        Assert.Equal(false, profiles[0].RememberKey);
        Assert.Empty(vault.Store);
    }

    [Fact]
    public void ForgetProviderKey_AfterChangingEndpoint_DeletesPreviousAndEditedTargets()
    {
        var vault = new FakeCredentialVault();
        var disk = new FakeProfilesDisk();
        var oldOpts = new ProviderOptions("deepseek", "deepseek-chat", "");
        var editedOpts = new ProviderOptions("openai-compatible", "custom", "", "https://edited.example.invalid/v1");
        var savedProfile = new SavedProviderProfile("p1", "Primary", oldOpts.Provider, oldOpts.Model, null, "", RememberKey: true);
        var profiles = new List<SavedProviderProfile> { savedProfile };
        vault.SeedV2(oldOpts, "p1", Secret);
        vault.SeedLegacy(oldOpts, Secret);
        vault.SeedV2(editedOpts, "p1", Other);
        vault.SeedLegacy(editedOpts, Other);

        bool ok = ProviderCredentialLifecycle.ForgetActiveKey(
            profiles, "p1", editedOpts, () => disk.Persist(profiles), vault.DeleteTarget);

        Assert.True(ok);
        Assert.Equal(false, profiles[0].RememberKey);
        Assert.Equal(false, Assert.Single(disk.Snapshot).RememberKey);
        Assert.Empty(vault.Store);
    }

    [Fact]
    public void ForgetProviderKey_WithIncompleteOrClearedCustomUrl_StillDeletesSavedProfileKey()
    {
        var vault = new FakeCredentialVault();
        var disk = new FakeProfilesDisk();
        var savedOpts = new ProviderOptions("openai-compatible", "m1", "", "https://saved.example.invalid/v1");
        var savedProfile = new SavedProviderProfile("p1", "Primary", savedOpts.Provider, savedOpts.Model, savedOpts.BaseUrl, "", RememberKey: true);
        var profiles = new List<SavedProviderProfile> { savedProfile };
        vault.SeedV2(savedOpts, "p1", Secret);
        vault.SeedLegacy(savedOpts, Secret);

        // User cleared ApiUrl or typed a broken URL in UI before pressing Forget Key (RC2-CRED-2)
        var incompleteEdited = new ProviderOptions("openai-compatible", "m1", "", null);
        bool ok = ProviderCredentialLifecycle.ForgetActiveKey(
            profiles, "p1", incompleteEdited, () => disk.Persist(profiles), vault.DeleteTarget);

        Assert.True(ok);
        Assert.Equal(false, profiles[0].RememberKey);
        Assert.Empty(vault.Store);

        // Also verify a profile with a malformed saved BaseUrl can still be forgotten and deleted cleanly
        var brokenProfile = new SavedProviderProfile("p2", "Broken", "openai-compatible", "m", "http://remote-non-loopback.invalid/v1", "", RememberKey: true);
        profiles.Add(brokenProfile);
        string activeId = "p2";
        Assert.True(ProviderCredentialLifecycle.ForgetActiveKey(
            profiles, activeId, new ProviderOptions("openai-compatible", "m", "", "not a url"),
            () => disk.Persist(profiles), vault.DeleteTarget));
        Assert.Equal(false, profiles.Single(p => p.Id == "p2").RememberKey);
        Assert.True(ProviderCredentialLifecycle.DeleteProfile(
            profiles, ref activeId, () => disk.Persist(profiles), vault.DeleteTarget, out var deleted));
        Assert.Equal("p2", deleted?.Id);
        Assert.Equal("p1", activeId);
    }

    [Fact]
    public void SharedLegacyEndpoint_PreservesLegacyForActiveSibling_DeletesWhenLastOrSiblingOptedOut()
    {
        var vault = new FakeCredentialVault();
        var disk = new FakeProfilesDisk();
        var sharedOpts = new ProviderOptions("openai-compatible", "m1", "", "https://shared.example.invalid/v1");
        var p1 = new SavedProviderProfile("p1", "First", sharedOpts.Provider, sharedOpts.Model, sharedOpts.BaseUrl, "", RememberKey: true);
        var p2 = new SavedProviderProfile("p2", "Second", sharedOpts.Provider, sharedOpts.Model, sharedOpts.BaseUrl, "", RememberKey: true);
        var profiles = new List<SavedProviderProfile> { p1, p2 };
        vault.SeedV2(sharedOpts, "p1", Secret);
        vault.SeedLegacy(sharedOpts, Other);

        // 1. Forgetting p1 deletes p1's v2 key, preserves shared legacy key for active sibling p2
        Assert.True(ProviderCredentialLifecycle.ForgetActiveKey(
            profiles, "p1", sharedOpts, () => disk.Persist(profiles), vault.DeleteTarget));
        Assert.DoesNotContain(ProviderCredentialScope.Target(sharedOpts, "p1"), vault.Store.Keys);
        Assert.Contains(ProviderCredentialScope.LegacyTarget(sharedOpts, "Locara"), vault.Store.Keys);
        Assert.Contains(ProviderCredentialScope.LegacyTarget(sharedOpts, "Locara2"), vault.Store.Keys);
        Assert.Equal(Other, ProviderCredentialLifecycle.ReadSavedKey(sharedOpts, profiles[1], vault.Read));
        Assert.Empty(ProviderCredentialLifecycle.ReadSavedKey(sharedOpts, profiles[0], vault.Read));

        // 2. Now p1 has RememberKey=false; forgetting p2 (the last active user) MUST delete the legacy keys
        Assert.True(ProviderCredentialLifecycle.ForgetActiveKey(
            profiles, "p2", sharedOpts, () => disk.Persist(profiles), vault.DeleteTarget));
        Assert.Empty(vault.Store);
    }

    [Fact]
    public void NullBaseUrlSibling_DoesNotFalselyShareCustomHostPortOrSchemeLegacyKey()
    {
        var vault = new FakeCredentialVault();
        var disk = new FakeProfilesDisk();

        // Trigger 1 (RC2-CRED-1): built-in gemini with custom authority-only BaseUrl vs sibling with BaseUrl=null
        var customGemini = new ProviderOptions("gemini", "g", "", "https://proxy.example.invalid");
        var customPortGemini = new ProviderOptions("gemini", "g", "", "https://generativelanguage.googleapis.com:8443");
        var pCustom = new SavedProviderProfile("p-custom", "Proxy", "gemini", "g", customGemini.BaseUrl, "", RememberKey: true);
        var pPort = new SavedProviderProfile("p-port", "AltPort", "gemini", "g", customPortGemini.BaseUrl, "", RememberKey: true);
        var pDefault = new SavedProviderProfile("p-default", "Default", "gemini", "g", null, "", RememberKey: true);
        var profiles = new List<SavedProviderProfile> { pCustom, pPort, pDefault };
        vault.SeedV2(customGemini, "p-custom", Secret);
        vault.SeedLegacy(customGemini, Secret);
        vault.SeedV2(customPortGemini, "p-port", Other);
        vault.SeedLegacy(customPortGemini, Other);

        Assert.True(ProviderCredentialLifecycle.ForgetActiveKey(
            profiles, "p-custom", customGemini, () => disk.Persist(profiles), vault.DeleteTarget));
        Assert.DoesNotContain(ProviderCredentialScope.LegacyTarget(customGemini, "Locara"), vault.Store.Keys);
        Assert.DoesNotContain(ProviderCredentialScope.LegacyTarget(customGemini, "Locara2"), vault.Store.Keys);

        Assert.True(ProviderCredentialLifecycle.ForgetActiveKey(
            profiles, "p-port", customPortGemini, () => disk.Persist(profiles), vault.DeleteTarget));
        Assert.DoesNotContain(ProviderCredentialScope.LegacyTarget(customPortGemini, "Locara"), vault.Store.Keys);
        Assert.DoesNotContain(ProviderCredentialScope.LegacyTarget(customPortGemini, "Locara2"), vault.Store.Keys);

        // Trigger 2 (RC2-CRED-1): openai-compatible with authority-only BaseUrl vs newly-added incomplete sibling (BaseUrl=null)
        var customOpenAi = new ProviderOptions("openai-compatible", "m", "", "https://api.example.invalid");
        var pOpenAi = new SavedProviderProfile("p-oa", "OA", "openai-compatible", "m", customOpenAi.BaseUrl, "", RememberKey: true);
        var pBlankSibling = new SavedProviderProfile("p-blank", "NewConn", "openai-compatible", "", null, "", RememberKey: null);
        var oaProfiles = new List<SavedProviderProfile> { pOpenAi, pBlankSibling };
        vault.SeedV2(customOpenAi, "p-oa", Secret);
        vault.SeedLegacy(customOpenAi, Secret);

        Assert.True(ProviderCredentialLifecycle.ForgetActiveKey(
            oaProfiles, "p-oa", customOpenAi, () => disk.Persist(oaProfiles), vault.DeleteTarget));
        Assert.Empty(vault.Store);
    }

    [Fact]
    public void DifferentPortsAndSchemes_DeleteTargetsIndependentlyWithoutCrossDeletion()
    {
        var vault = new FakeCredentialVault();
        var disk = new FakeProfilesDisk();
        var https8443 = new ProviderOptions("openai-compatible", "m", "", "https://localhost:8443/v1");
        var https8444 = new ProviderOptions("openai-compatible", "m", "", "https://localhost:8444/v1");
        var http8443 = new ProviderOptions("openai-compatible", "m", "", "http://localhost:8443/v1");

        var p1 = new SavedProviderProfile("p1", "P1", https8443.Provider, "m", https8443.BaseUrl, "", RememberKey: true);
        var p2 = new SavedProviderProfile("p2", "P2", https8444.Provider, "m", https8444.BaseUrl, "", RememberKey: true);
        var p3 = new SavedProviderProfile("p3", "P3", http8443.Provider, "m", http8443.BaseUrl, "", RememberKey: true);
        var profiles = new List<SavedProviderProfile> { p1, p2, p3 };

        vault.SeedV2(https8443, "p1", "k1");
        vault.SeedLegacy(https8443, "k1-legacy");
        vault.SeedV2(https8444, "p2", "k2");
        vault.SeedLegacy(https8444, "k2-legacy");
        vault.SeedV2(http8443, "p3", "k3");
        vault.SeedLegacy(http8443, "k3-legacy");

        Assert.True(ProviderCredentialLifecycle.ForgetActiveKey(
            profiles, "p1", https8443, () => disk.Persist(profiles), vault.DeleteTarget));

        Assert.Empty(ProviderCredentialLifecycle.ReadSavedKey(https8443, profiles[0], vault.Read));
        Assert.DoesNotContain(ProviderCredentialScope.LegacyTarget(https8443, "Locara"), vault.Store.Keys);
        Assert.Equal("k2", ProviderCredentialLifecycle.ReadSavedKey(https8444, profiles[1], vault.Read));
        Assert.Contains(ProviderCredentialScope.LegacyTarget(https8444, "Locara"), vault.Store.Keys);
        Assert.Equal("k3", ProviderCredentialLifecycle.ReadSavedKey(http8443, profiles[2], vault.Read));
        Assert.Contains(ProviderCredentialScope.LegacyTarget(http8443, "Locara"), vault.Store.Keys);
    }

    [Fact]
    public void LocalLoopbackProvider_AutoUnchecksKeepApiKey_AndForgetsPreviousRemoteKey()
    {
        var vault = new FakeCredentialVault();
        var disk = new FakeProfilesDisk();
        var remoteOpts = new ProviderOptions("openai-compatible", "gpt-4o", "", "https://remote.example.invalid/v1");
        var localOpts = new ProviderOptions("openai-compatible", "llama3", "", "http://127.0.0.1:11434/v1");
        var p1 = new SavedProviderProfile("p1", "Main", remoteOpts.Provider, remoteOpts.Model, remoteOpts.BaseUrl, "", RememberKey: true);
        var profiles = new List<SavedProviderProfile> { p1 };
        vault.SeedV2(remoteOpts, "p1", Secret);
        vault.SeedLegacy(remoteOpts, Secret);

        // 1. SaveProfile with requestedKeepKey=true on keyless loopback auto-unchecks KeepApiKey and forgets prior remote key
        bool saved = ProviderCredentialLifecycle.SaveProfile(
            profiles, "p1", p1 with { BaseUrl = localOpts.BaseUrl, Model = localOpts.Model },
            localOpts, enteredApiKey: "", requestedKeepKey: true,
            () => disk.Persist(profiles), vault.Write, vault.DeleteTarget, out bool effectiveKeepKey);

        Assert.True(saved);
        Assert.False(effectiveKeepKey);
        Assert.Equal(false, profiles[0].RememberKey);
        Assert.Empty(vault.Store);

        // 2. ApplyLocalPreset matching existing profile name forgets previous remote key and sets RememberKey=false
        var namedRemote = new SavedProviderProfile("p-ollama", LocalLlmPresets.Ollama.ProfileName,
            "deepseek", "deepseek-chat", null, "", RememberKey: true);
        var deepseekOpts = new ProviderOptions("deepseek", "deepseek-chat", "");
        var presetProfiles = new List<SavedProviderProfile> { namedRemote };
        string activeId = "p-ollama";
        vault.SeedV2(deepseekOpts, "p-ollama", Secret);
        vault.SeedLegacy(deepseekOpts, Secret);

        Assert.True(ProviderCredentialLifecycle.ApplyLocalPreset(
            presetProfiles, ref activeId, LocalLlmPresets.Ollama,
            () => disk.Persist(presetProfiles), vault.DeleteTarget, out var applied));
        Assert.NotNull(applied);
        Assert.Equal(false, applied!.RememberKey);
        Assert.Equal(LocalLlmPresets.Ollama.BaseUrl, applied.BaseUrl);
        Assert.Empty(vault.Store);
    }

    [Fact]
    public void CredentialDeleteFailure_PreservesRememberKeyAndDoesNotPersistPartialProfileState()
    {
        var vault = new FakeCredentialVault();
        var disk = new FakeProfilesDisk();
        var opts = new ProviderOptions("openai-compatible", "m1", "", "https://api.example.invalid/v1");
        var p1 = new SavedProviderProfile("p1", "Primary", opts.Provider, opts.Model, opts.BaseUrl, "", RememberKey: true);
        var profiles = new List<SavedProviderProfile> { p1 };
        disk.Persist(profiles);
        vault.SeedV2(opts, "p1", Secret);
        vault.SeedLegacy(opts, Secret);
        vault.FailDeleteWhen = _ => true;

        Assert.Throws<Win32Exception>(() => ProviderCredentialLifecycle.SaveProfile(
            profiles, "p1", p1, opts, "", requestedKeepKey: false,
            () => disk.Persist(profiles), vault.Write, vault.DeleteTarget, out _));
        Assert.Equal(true, profiles[0].RememberKey);
        Assert.Equal(true, Assert.Single(disk.Snapshot).RememberKey);
        Assert.Equal(Secret, ProviderCredentialLifecycle.ReadSavedKey(opts, profiles[0], vault.Read));

        Assert.Throws<Win32Exception>(() => ProviderCredentialLifecycle.ForgetActiveKey(
            profiles, "p1", opts, () => disk.Persist(profiles), vault.DeleteTarget));
        Assert.Equal(true, profiles[0].RememberKey);
        Assert.Equal(true, Assert.Single(disk.Snapshot).RememberKey);
    }

    [Fact]
    public void ProfilePersistFailure_RollsBackInMemoryProfileAndAvoidsSilentResurrection()
    {
        var vault = new FakeCredentialVault();
        var disk = new FakeProfilesDisk();
        var sharedOpts = new ProviderOptions("openai-compatible", "m1", "", "https://shared.example.invalid/v1");
        var p1 = new SavedProviderProfile("p1", "First", sharedOpts.Provider, sharedOpts.Model, sharedOpts.BaseUrl, "", RememberKey: true);
        var p2 = new SavedProviderProfile("p2", "Second", sharedOpts.Provider, sharedOpts.Model, sharedOpts.BaseUrl, "", RememberKey: true);
        var profiles = new List<SavedProviderProfile> { p1, p2 };
        disk.Persist(profiles);
        vault.SeedV2(sharedOpts, "p1", Secret);
        vault.SeedLegacy(sharedOpts, Other);

        disk.FailNextPersist = true;

        // 1. ForgetActiveKey fails persist -> rolls back memory AND does not mutate Vault (no v2 loss / silent legacy resurrection)
        Assert.False(ProviderCredentialLifecycle.ForgetActiveKey(
            profiles, "p1", sharedOpts, () => disk.Persist(profiles), vault.DeleteTarget));
        Assert.Equal(true, profiles[0].RememberKey);
        Assert.Equal(Secret, vault.Store[ProviderCredentialScope.Target(sharedOpts, "p1")]);
        Assert.Equal(Other, vault.Store[ProviderCredentialScope.LegacyTarget(sharedOpts, "Locara")]);

        // 2. SaveProfile fails persist -> rolls back memory AND does not mutate Vault
        Assert.False(ProviderCredentialLifecycle.SaveProfile(
            profiles, "p1", p1 with { Model = "changed-model" }, sharedOpts with { Model = "changed-model" },
            "", requestedKeepKey: false, () => disk.Persist(profiles), vault.Write, vault.DeleteTarget, out _));
        Assert.Equal("m1", profiles[0].Model);
        Assert.Equal(true, profiles[0].RememberKey);
        Assert.Equal(Secret, vault.Store[ProviderCredentialScope.Target(sharedOpts, "p1")]);

        // 3. DeleteProfile fails persist -> restores deleted profile & activeId AND leaves Vault untouched
        string activeId = "p1";
        Assert.False(ProviderCredentialLifecycle.DeleteProfile(
            profiles, ref activeId, () => disk.Persist(profiles), vault.DeleteTarget, out var deleted));
        Assert.Null(deleted);
        Assert.Equal("p1", activeId);
        Assert.Equal(2, profiles.Count);
        Assert.Equal(Secret, vault.Store[ProviderCredentialScope.Target(sharedOpts, "p1")]);
    }

    [Fact]
    public void RestartWithRememberKeyFalse_NeverReadsSharedLegacyOrV2Key()
    {
        var vault = new FakeCredentialVault();
        var disk = new FakeProfilesDisk();
        var sharedOpts = new ProviderOptions("openai-compatible", "m1", "", "https://shared.example.invalid/v1");
        var p1 = new SavedProviderProfile("p1", "First", sharedOpts.Provider, sharedOpts.Model, sharedOpts.BaseUrl, "", RememberKey: true);
        var p2 = new SavedProviderProfile("p2", "Second", sharedOpts.Provider, sharedOpts.Model, sharedOpts.BaseUrl, "", RememberKey: true);
        var profiles = new List<SavedProviderProfile> { p1, p2 };
        vault.SeedV2(sharedOpts, "p1", Secret);
        vault.SeedLegacy(sharedOpts, Other);

        Assert.True(ProviderCredentialLifecycle.ForgetActiveKey(
            profiles, "p1", sharedOpts, () => disk.Persist(profiles), vault.DeleteTarget));

        // Simulate app restart via JSON round-trip of persisted profiles
        string json = JsonSerializer.Serialize(disk.Snapshot);
        var reloaded = JsonSerializer.Deserialize<List<SavedProviderProfile>>(json)!;
        var reloadedP1 = reloaded.Single(p => p.Id == "p1");
        var reloadedP2 = reloaded.Single(p => p.Id == "p2");

        Assert.Equal(false, reloadedP1.RememberKey);
        Assert.Empty(ProviderCredentialLifecycle.ReadSavedKey(sharedOpts, reloadedP1, vault.Read));
        // Even if a v2 key were externally re-seeded for p1, RememberKey=false refuses to read it
        vault.SeedV2(sharedOpts, "p1", "externally-seeded");
        Assert.Empty(ProviderCredentialLifecycle.ReadSavedKey(sharedOpts, reloadedP1, vault.Read));
        // Sibling p2 still reads its shared legacy key cleanly
        Assert.Equal(Other, ProviderCredentialLifecycle.ReadSavedKey(sharedOpts, reloadedP2, vault.Read));
    }
}
