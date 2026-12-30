using Locara.Core;
using Locara.Desktop;
using Xunit;

namespace Locara.Checks;

public sealed class StudioWorkflowTests
{
    private static string DesktopDir()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "Locara.slnx"))) root = root.Parent;
        return Path.Combine(root!.FullName, "src", "Locara.Desktop");
    }

    private static string Desktop(string name) =>
        File.ReadAllText(Path.Combine(DesktopDir(), name));

    private static string DesktopMainAndViewsXaml()
    {
        string desktop = DesktopDir();
        var files = new List<string> { Path.Combine(desktop, "MainWindow.xaml") };
        string viewsDir = Path.Combine(desktop, "Views");
        if (Directory.Exists(viewsDir))
            files.AddRange(Directory.GetFiles(viewsDir, "*.xaml", SearchOption.TopDirectoryOnly).OrderBy(p => p, StringComparer.OrdinalIgnoreCase));
        return string.Join(Environment.NewLine, files.Select(File.ReadAllText));
    }

    [Fact]
    public void ScanPersistsRenpyGuidanceAndReleasesProjectHandle()
    {
        using var ws = new TempWorkspace();
        string root = Directory.CreateDirectory(ws.PathOf("fixture")).FullName;
        string folder = Directory.CreateDirectory(Path.Combine(root, "game")).FullName;
        File.WriteAllText(Path.Combine(folder, "script.rpy"), "label start:\n    \"Hello there\"\n");
        string path = ws.PathOf("project");
        using (var project = ProjectStore.Create(path, "Trial", root))
        {
            var service = new ProjectService(project);
            Assert.True(service.Capabilities().CanGenerateTemplates);
            service.Scan();
        }
        using (var reopened = ProjectStore.OpenReadOnly(path))
            Assert.Contains(new ProjectSettings(reopened).ReadScanAdvisories(), d => d.Code == DiagnosticCode.RenpyTemplatesMissing);
        File.Move(Path.Combine(path, "project.db"), Path.Combine(path, "closed.db"));
    }

    [Fact]
    public void RangeSeparatorsAreNotNegativeSigns()
    {
        Assert.False(WorkflowReview.DetailsChanged("10-12", "١٠–١٢"));
        Assert.True(WorkflowReview.DetailsChanged("-12", "12"));
    }

    [Fact]
    public void OneShellExposesBothLevelsAndPreservesEscapes()
    {
        var page = DesktopMainAndViewsXaml();
        Assert.Contains("StudioModeButton", page);
        foreach (var name in new[] { "BotAdvancedOptionsExpander", "EditorToolsMenu", "ChatBridgeButton",
            "SourceAdvancedExpander", "DirectRestoreButton", "BudgetCapBadge", "HeaderCancelButton" })
            Assert.Contains($"x:Name=\"{name}\"", page);
        var mode = Desktop("MainWindow.Workflow.cs");
        Assert.Contains("!simpleMode", mode);
        Assert.Contains("!SaveEdits()", mode);
        Assert.Contains("preparingTeam", mode);
        int hiddenStart = mode.IndexOf("new UIElement[]", StringComparison.Ordinal);
        int hiddenEnd = mode.IndexOf("control.Visibility", hiddenStart, StringComparison.Ordinal);
        Assert.True(hiddenStart >= 0 && hiddenEnd > hiddenStart);
        Assert.DoesNotContain("EditorToolsMenu", mode[hiddenStart..hiddenEnd], StringComparison.Ordinal);
    }

    [Fact]
    public void ScanAdviceComesFromActiveUnitsWithoutChangingTheProject()
    {
        using var ws = new TempWorkspace();
        string dir = Directory.CreateDirectory(ws.PathOf("fixture")).FullName;
        File.WriteAllText(Path.Combine(dir, "en.json"), "{\"a\":\"Hello {0}\",\"b\":\"Hello {0}\",\"c\":\"Go home\"}");
        using var store = ProjectStore.Create(ws.PathOf("test"), "Trial", dir);
        var svc = new ProjectService(store);
        svc.Scan();
        using var reader = ProjectStore.OpenReadOnly(store.DirectoryPath);
        var info = WorkflowAnalysis.Read(reader, svc.ScannedFiles());
        Assert.Equal(1, info.Duplicates);
        Assert.Equal(2, info.Protected);
        Assert.Contains("en", info.Locales);
        Assert.Contains("Hello {0}", info.RepeatedTerms);
        Assert.False(info.SpecificEngine);
        Assert.Equal(3, store.ReviewCounts()["pending"]);
    }

    [Fact]
    public async Task ReopenDrainedRunSkipsAlreadySavedBatches()
    {
        using var ws = new TempWorkspace();
        string file = ws.PathOf("strings.json");
        File.WriteAllText(file, "{\"a\":\"One\",\"b\":\"Two\",\"c\":\"Three\"}");
        var options = TestHelpers.ScopedOptions with { BatchSize = 1, MaxRequests = 8 };
        string directory = ws.PathOf("paused");
        var seen = new HashSet<string>();
        using var drain = new CancellationTokenSource();
        Task<string> Reply(TeamRequest request, CancellationToken token)
        {
            using var json = System.Text.Json.JsonDocument.Parse(request.Data);
            var entry = json.RootElement.GetProperty("entries")[0];
            string id = entry.GetProperty("id").GetString()!;
            Assert.True(seen.Add(entry.GetProperty("source").GetString()!));
            drain.Cancel();
            return Task.FromResult(System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string> { [id] = "ترجمة" }));
        }
        using (var project = ProjectStore.Create(directory, "Test", file))
        {
            new ProjectService(project).Scan();
            var team = new TranslationTeam(project);
            var plan = team.Capture(project.Units(), options, new(Workers: 1, BatchSize: 1, FastMode: true));
            var paused = await team.Run(plan, options, null, send: Reply, drainAfterCurrentBatch: drain.Token);
            Assert.Equal(1, paused.Completed);
            Assert.NotEmpty(paused.PauseReason);
        }
        using var reopened = new ProjectStore(directory);
        var resumed = new TranslationTeam(reopened);
        var done = await resumed.Run(resumed.Latest!, options, null, send: Reply);
        Assert.Equal(3, done.Completed);
        Assert.Equal(3, seen.Count);
        Assert.Equal(3, reopened.ReviewCounts()["review"]);
        Assert.Equal(0, reopened.ReviewCounts()["approved"]);
    }

    [Theory]
    [InlineData(true, 3, 2)]
    [InlineData(true, 10, 4)]
    [InlineData(false, 3, 1)]
    [InlineData(true, 2, 1)]
    public async Task AlternateRouteRequiresConsentAndRequestBudget(bool allowed, int cap, int expected)
    {
        using var ws = new TempWorkspace();
        string file = ws.PathOf("strings.json");
        bool full = cap == 10;
        File.WriteAllText(file, full ? "{\"a\":\"Start game\",\"b\":\"Quit game\",\"c\":\"Options\",\"d\":\"Credits\"}"
            : "{\"a\":\"Start game\",\"b\":\"Quit game\"}");
        using var store = ProjectStore.Create(ws.PathOf("project"), "Trial", file);
        new ProjectService(store).Scan();
        var primary = TestHelpers.ScopedOptions with { BatchSize = 1, MaxRequests = cap };
        var profiles = new Dictionary<string, ProviderOptions> {
            ["a"] = new("openai-compatible", "first", "", "http://127.0.0.1:3210/v1"),
            ["b"] = new("openai-compatible", "second", "", "http://127.0.0.1:3211/v1")
        };
        var settings = new TeamSettings(Workers: 2, BatchSize: 1, FastMode: !full,
            WorkerTargets: new() { [1] = new("a"), [2] = new("b") });
        var team = new TranslationTeam(store) { AllowWorkerFailover = allowed };
        var plan = team.Capture(store.Units(), primary, settings, profiles);
        var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int requests = 0;
        var transferred = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>();
        var done = await team.Run(plan, primary, null, send: async (req, token) =>
        {
            if (Interlocked.Increment(ref requests) >= 2) both.TrySetResult();
            await both.Task.WaitAsync(TimeSpan.FromSeconds(4), token);
            using var json = System.Text.Json.JsonDocument.Parse(req.Data);
            var entry = json.RootElement.GetProperty("entries")[0];
            string id = entry.GetProperty("id").GetString()!;
            string line = entry.GetProperty("source").GetString()!;
            if (req.Role == "reviewer")
            {
                if (transferred.ContainsKey(line)) Assert.Equal("b", req.Profile);
                return System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object> { [id] = new { ok = true, reason = "", suggestion = "" } });
            }
            if (req.Profile == "a")
            {
                bool firstAttempt = transferred.TryAdd(line, true);
                throw new ProviderHttpException("unavailable", firstAttempt ? System.Net.HttpStatusCode.ServiceUnavailable
                    : System.Net.HttpStatusCode.Unauthorized);
            }
            return System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string> { [id] = "تجربة" });
        }, profiles: profiles);
        Assert.Equal(expected, done.Completed);
        Assert.Equal(expected, store.ReviewCounts()["review"]);
        Assert.Equal(requests, done.Usage.Requests);
        Assert.True(requests <= cap);
    }

    [Fact]
    public void FocusedReviewUsesRealQaAndNeverApprovesOrExpandsAnEmptyQueue()
    {
        using var ws = new TempWorkspace();
        string file = ws.PathOf("strings.json");
        File.WriteAllText(file, "{\"a\":\"Hello {0}\",\"b\":\"New game\",\"c\":\"Settings\",\"d\":\"Exit game\",\"e\":\"Pending line\",\"f\":\"Music volume\",\"g\":\"Window size\"}");
        using var store = ProjectStore.Create(ws.PathOf("project"), "Trial", file);
        new ProjectService(store).Scan();
        var rows = store.Units().ToDictionary(row => row.Source);
        rows["Hello {0}"].Target = "مرحبًا";
        rows["New game"].Target = "New game";
        rows["Settings"].Target = "خروج";
        rows["Exit game"].Target = "خروج";
        rows["Music volume"].Target = "مستوى الصوت";
        rows["Window size"].Target = "حجم النافذة 999";
        store.SavePage(rows.Values.Where(u => u.Target.Length != 0).Select(u => (u, false)).ToList());
        using var reader = ProjectStore.OpenReadOnly(store.DirectoryPath);
        var queue = WorkflowReview.Read(reader);
        Assert.True(queue.Reasons[rows["Hello {0}"].Id].HasFlag(ReviewReason.Format));
        Assert.True(queue.Reasons[rows["New game"].Id].HasFlag(ReviewReason.Untranslated));
        Assert.True(queue.Reasons[rows["Settings"].Id].HasFlag(ReviewReason.DifferentSources));
        Assert.True(queue.Reasons[rows["Window size"].Id].HasFlag(ReviewReason.AddedDetails));
        Assert.DoesNotContain(rows["Music volume"].Id, queue.Reasons.Keys);
        Assert.DoesNotContain(rows["Pending line"].Id, queue.Reasons.Keys);
        Assert.Empty(reader.FilteredUnits("", "attention", new HashSet<string>(), ContentCategory.All, "generic", 0, 100));
        Assert.Equal(0, store.ReviewCounts()["approved"]);
        Assert.Throws<OperationCanceledException>(() => store.ApproveUnflaggedDrafts(new CancellationToken(true)));
        Assert.Equal(0, store.ReviewCounts()["approved"]);
        Assert.Equal(1, store.ApproveUnflaggedDrafts(default));
        Assert.Equal("Music volume", Assert.Single(store.Units(status: "approved")).Source);
    }

    [Fact]
    public async Task RejectionReasonIsRedactedBeforePersistenceAndCorrection()
    {
        using var ws = new TempWorkspace();
        string file = ws.PathOf("strings.json");
        File.WriteAllText(file, "{\"a\":\"Start game\"}");
        using var store = ProjectStore.Create(ws.PathOf("project"), "Trial", file);
        new ProjectService(store).Scan();
        const string marker = "synthetic-review-canary";
        var options = TestHelpers.ScopedOptions with { MaxRequests = 4, ApiKey = marker };
        var team = new TranslationTeam(store);
        var plan = team.Capture(store.Units(), options, new TeamSettings(Workers: 1));
        string persisted = "", replayed = "";
        int reviews = 0;
        await team.Run(plan, options, null, send: (req, token) =>
        {
            using var json = System.Text.Json.JsonDocument.Parse(req.Data);
            var entry = json.RootElement.GetProperty("entries")[0];
            string id = entry.GetProperty("id").GetString()!;
            if (reviews == 1 && req.Role != "reviewer")
            {
                persisted = store.Query("SELECT reviews_json FROM team_batches", r => r.GetString(0)).Single();
                replayed = entry.GetProperty("reason").GetString()!;
            }
            object response = req.Role == "reviewer"
                ? new { ok = ++reviews > 1, reason = "Tone " + marker, suggestion = "" }
                : "تجربة";
            return Task.FromResult(System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object> { [id] = response }));
        });
        Assert.Contains("Tone", persisted);
        Assert.DoesNotContain(marker, persisted);
        Assert.Contains("Tone", replayed);
        Assert.DoesNotContain(marker, replayed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReviewDiagnosticNeverExposesKnownKeysInSampleOrResumedWork(bool preview)
    {
        using var ws = new TempWorkspace();
        string file = ws.PathOf("strings.json");
        File.WriteAllText(file, "{\"a\":\"Start game\"}");
        using var store = ProjectStore.Create(ws.PathOf("project"), "Trial", file);
        new ProjectService(store).Scan();
        const string marker = "synthetic-resume-canary";
        var options = TestHelpers.ScopedOptions with { MaxRequests = 4, ApiKey = marker };
        var team = new TranslationTeam(store);
        var settings = new TeamSettings(Workers: 1);
        string reason = "";
        static string Reply(string id, object response) =>
            System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object> { [id] = response });
        if (preview)
        {
            var sample = await team.PreviewSampleAsync(store.Units(), options, settings, saveDrafts: false, send: (req, token) =>
            {
                using var json = System.Text.Json.JsonDocument.Parse(req.Data);
                string id = json.RootElement.GetProperty("entries")[0].GetProperty("id").GetString()!;
                string response = req.Role == "reviewer" ? Reply(id, new { ok = false, reason = "Tone " + marker }) : Reply(id, "تجربة");
                return Task.FromResult(new StructuredResponse(response, new()));
            });
            reason = Assert.Single(sample.Items).QaNote;
        }
        else
        {
            var plan = team.Capture(store.Units(), options, settings);
            await team.Run(plan, options, null, drainAfterCurrentBatch: new CancellationToken(canceled: true));
            var unitId = Assert.Single(store.Units()).Id;
            store.Execute("UPDATE team_batches SET stage='correct', reviews_json=$r, drafts_json=$d WHERE run_id=$id",
                ("$r", Reply(unitId, new { ok = false, reason = "Tone " + marker })),
                ("$d", Reply(unitId, "تجربة")), ("$id", plan.Id));
            await team.Run(team.Latest!, options, null, send: (req, token) =>
            {
                using var json = System.Text.Json.JsonDocument.Parse(req.Data);
                var entry = json.RootElement.GetProperty("entries")[0];
                string id = entry.GetProperty("id").GetString()!;
                if (req.Role != "reviewer") reason = entry.GetProperty("reason").GetString()!;
                return Task.FromResult(req.Role == "reviewer" ? Reply(id, new { ok = true }) : Reply(id, "بدء اللعبة"));
            });
        }
        Assert.Contains("Tone", reason);
        Assert.DoesNotContain(marker, reason);
    }

    [Theory]
    [InlineData("-5", "5", true)]
    [InlineData("1.5", "5.1", true)]
    [InlineData("-1.5", "−١٫٥", false)]
    [InlineData("50", "5", true)]
    [InlineData("٥٠", "٥", true)]
    [InlineData("50", "٥٠", false)]
    [InlineData("50", "", true)]
    public void NumbersAreComparedAsWholeValuesAcrossArabicAndLatinDigits(string source, string target, bool flagged)
    {
        Assert.Equal(flagged, WorkflowReview.DetailsChanged("Points " + source, "النقاط " + target));
    }

    [Theory]
    [InlineData(InPlaceInstallHealth.ModifiedExternally, 1, true, "Recovery")]
    [InlineData(InPlaceInstallHealth.RecoveryRequired, 1, false, "Recovery")]
    [InlineData(InPlaceInstallHealth.DifferentDestination, 1, true, "Recovery")]
    [InlineData(InPlaceInstallHealth.Installed, 1, false, "Installed")]
    [InlineData(InPlaceInstallHealth.Absent, 0, false, "Review")]
    [InlineData(InPlaceInstallHealth.Absent, 3, true, "Files")]
    [InlineData(InPlaceInstallHealth.VerifiedRestored, 1, false, "Preview")]
    public void DeliveryProtectsRecoveryBeforeOtherActions(InPlaceInstallHealth health, int approved, bool blocked, string step)
    {
        Assert.Equal(step, DeliveryGuide.Next(health, approved, blocked).ToString());
    }
}
