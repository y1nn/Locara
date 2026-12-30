using Locara.Core;
using Locara.Desktop;
using System.Xml.Linq;
using Xunit;

namespace Locara.Checks;

public sealed class StudioRemediationTests
{
    private static string DesktopDir()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "Locara.slnx"))) root = root.Parent;
        return Path.Combine(root!.FullName, "src", "Locara.Desktop");
    }

    private static string Source(string file) =>
        File.ReadAllText(Path.Combine(DesktopDir(), file));

    private static IEnumerable<string> MainAndViewXamlFiles()
    {
        string desktop = DesktopDir();
        yield return Path.Combine(desktop, "MainWindow.xaml");
        string viewsDir = Path.Combine(desktop, "Views");
        if (Directory.Exists(viewsDir))
        {
            foreach (string file in Directory.GetFiles(viewsDir, "*.xaml", SearchOption.TopDirectoryOnly)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                yield return file;
        }
    }

    [Fact]
    public void H1_StatusIsExplicitAndClearedOnNavigation()
    {
        foreach (var file in new[] { "MainWindow.xaml.cs", "MainWindow.Project.cs", "MainWindow.Editor.cs", "MainWindow.Build.cs" })
            Assert.DoesNotContain("Status.Text ==", Source(file));
        Assert.Contains("ClearNotification()", Source("MainWindow.Overview.cs"));
        Assert.Contains("NoticeKind.Warning", Source("MainWindow.xaml.cs"));
    }

    [Fact]
    public void H2_SecondaryWindowsUseActiveLanguage()
    {
        foreach (var name in new[] { "ChatBridge", "ReviewExchange", "PatchImport", "SourcePicker", "ScoutPlan", "TeamSetup" })
            Assert.Contains("StudioStrings", Source(name + "Window.cs"));
        foreach (var file in new[]
        {
            "ChatBridgeWindow.CopyPaste.cs",
            "ChatBridgeWindow.AgentPack.cs",
            "PatchImportWindow.Glossary.cs",
            "PatchImportWindow.Patch.cs",
            "Dialogs/ArabicInspectionWindow.cs",
            "Dialogs/DialogueReviewWindow.cs",
            "Dialogs/ScanCoverageWindow.cs",
            "Dialogs/OutputVerificationWindow.cs",
            "Dialogs/RoleModelsWindow.cs",
            "Dialogs/WorldMemoryWindow.cs",
            "Dialogs/LocalBenchmarkWindow.cs",
            "Dialogs/UnrealTextGroupsWindow.cs"
        })
            Assert.Contains("StudioStrings", Source(file));
        Assert.DoesNotMatch("[ء-ي]", Source("ExtractionWindow.xaml"));
    }

    [Fact]
    public void H3_ArabicDataIsIndependentOfChromeDirection()
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var nodes = MainAndViewXamlFiles()
            .SelectMany(file => XDocument.Parse(File.ReadAllText(file)).Descendants())
            .ToList();
        foreach (var node in nodes.Where(n => ((string?)n.Attribute(x + "Name"))?.StartsWith("FontPreview", StringComparison.Ordinal) == true
            || (string?)n.Attribute("Text") is "{Binding TargetPreview}" or "{Binding Value}" or "{Binding Target, UpdateSourceTrigger=PropertyChanged}"))
            Assert.Equal((string?)node.Attribute("Text") == "{Binding TargetPreview}" ? "{Binding TargetDirection}" : "RightToLeft", (string?)node.Attribute("FlowDirection"));
        Assert.DoesNotContain(nodes, n => (string?)n.Attribute("TextAlignment") == "Right" && (string?)n.Attribute(x + "Name") != "InspectorLivePreviewText");
    }

    [Fact]
    public void H4_ValidateBeforeAnyWriteOrReplacement()
    {
        var teamRuns = Source("MainWindow.TeamRuns.cs");
        var start = teamRuns[teamRuns.IndexOf("private async Task StartUnifiedTranslationCore()", StringComparison.Ordinal)..];
        int check = start.IndexOf("TryPrepareTeam(", StringComparison.Ordinal);
        Assert.True(check > 0);
        foreach (string step in new[] { "SaveEdits()", "ConfirmReplacingSession()", "PrefillProject(", "projSettings.UseSharedMemoryPrefill =" })
            Assert.True(check < start.IndexOf(step, StringComparison.Ordinal), step);
    }

    [Fact]
    public void H5_SaveConnectionIsIndependentOfRunBudget()
    {
        string code = Source("MainWindow.Providers.cs").Split("private void SaveProvider(")[1].Split("private ")[0];
        Assert.Contains("ReadConnection(", code);
        Assert.DoesNotContain("ReadProvider(", code);
    }

    [Theory]
    [InlineData("MainWindow.Games.cs")]
    [InlineData("MainWindow.Translation.cs")]
    [InlineData("MainWindow.Providers.cs")]
    [InlineData("MainWindow.Exchange.cs")]
    [InlineData("MainWindow.xaml.cs")]
    [InlineData("MainWindow.Project.cs")]
    [InlineData("MainWindow.Build.cs")]
    public void H6_DialogDeclinesAreDistinctFromTimeouts(string file)
    {
        Assert.DoesNotContain("throw new OperationCanceledException()", Source(file));
        Assert.Contains("catch (OperationCanceledException) when (work.Token.IsCancellationRequested)", Source("MainWindow.xaml.cs"));
    }

    [Fact]
    public void H7_ScoutSharesTheOperationLockAndGuardsBothContinuations()
    {
        var code = Source("MainWindow.Files.cs").Split("private async void RunAiScout(")[1].Split("private ")[0];
        Assert.Contains("await Run(", code);
        Assert.DoesNotContain("work = new", code);
        Assert.DoesNotContain("await RefreshRows()", code);
        Assert.True(code.Split("IsCurrentScout()").Length >= 4);
    }

    private static ProviderOptions Local => new("openai-compatible", "model", "", "http://127.0.0.1:8080/v1");
    private static ProviderOptions Remote => new("gemini", "model", "");

    [Fact]
    public void H4_RejectDeletedProfilesEvenWhenAssignmentWouldFallback()
    {
        var settings = new TeamSettings(TranslatorProfile: "deleted");
        var ex = Assert.Throws<SetupException>(() => ProviderReadiness.CheckRoutes(Local, settings, new Dictionary<string, ProviderOptions>(), 1, false));
        Assert.Equal(SetupPage.Routing, ex.Page);
    }

    [Fact]
    public void H4_RejectRoutedAzureAndMalformedEndpoint()
    {
        foreach (var invalid in new[] { new ProviderOptions("azure", "", ""), Local with { BaseUrl = "http://example.org" } })
        {
            var profiles = new Dictionary<string, ProviderOptions> { ["bad"] = invalid };
            var settings = new TeamSettings(WorkerTargets: new() { [1] = new("bad") });
            var ex = Assert.Throws<SetupException>(() => ProviderReadiness.CheckRoutes(Local, settings, profiles, 1, false));
            Assert.Equal(SetupPage.Routing, ex.Page);
        }
    }

    [Fact]
    public void H5_CredentialsFollowWorkerOverridesAndMode()
    {
        var profiles = new Dictionary<string, ProviderOptions> { ["offline"] = Local, ["remote"] = Remote };
        var settings = new TeamSettings(FastMode: true, WorkerTargets: new() { [1] = new("offline") });
        ProviderReadiness.CheckRoutes(Remote, settings, profiles, 1, false);
        var ex = Assert.Throws<SetupException>(() => ProviderReadiness.CheckRoutes(Remote, settings, profiles, 2, false));
        Assert.Equal(SetupPage.Connection, ex.Page);
        var review = new TeamSettings(ReviewerProfile: "remote", SupervisorProfile: "remote", FastMode: true);
        ProviderReadiness.CheckRoutes(Local, review, profiles, 1, false);
        Assert.Throws<SetupException>(() => ProviderReadiness.CheckRoutes(Local, review, profiles, 1, false, savedReviewer: true));
        Assert.Throws<SetupException>(() => ProviderReadiness.CheckRoutes(Local, review with { FastMode = false }, profiles, 1, false));
        Assert.Throws<SetupException>(() => ProviderReadiness.CheckRoutes(Local, review, profiles, 1, true));
    }

    [Fact]
    public void H5_RejectRemoteWithoutCredentialsAndUnsafeUrls()
    {
        ProviderReadiness.RequireKey(Local);
        ProviderReadiness.RequireKey(Remote with { ApiKey = "fixture" });
        Assert.Throws<SetupException>(() => ProviderReadiness.RequireKey(Remote with { ApiKey = " " }));
        Assert.Throws<ArgumentException>(() => ApiProvider.ResolveEndpoint(Local with { BaseUrl = "https://example.org?x=1" }));
    }

    [Fact]
    public void H1_IncompleteTeamRunsAndPartialImportsCannotReportCleanCompletion()
    {
        var complete = new TeamProgress(2, 2, 0, 3, new TranslationUsage(0, 0));
        Assert.False(RunOutcome.IsComplete(complete)); // Batch counters alone cannot prove completion.
        complete = complete with { Outcome = new TeamOutcome(3, 3) };
        Assert.True(RunOutcome.IsComplete(complete));
        Assert.False(RunOutcome.IsComplete(complete with { Unknown = 1 }));
        Assert.False(RunOutcome.IsComplete(complete with { PauseReason = "paused" }));
        Assert.False(RunOutcome.IsComplete(complete with { Total = 0, Completed = 0 }));
        Assert.False(RunOutcome.IsComplete(complete with { Completed = 1 }));
        Assert.False(RunOutcome.HasImportWarnings(3, 0, 0, 0));
        Assert.True(RunOutcome.HasImportWarnings(0, 0, 0, 0));
        Assert.True(RunOutcome.HasImportWarnings(3, 1, 0, 0));
        Assert.True(RunOutcome.HasImportWarnings(3, 0, 1, 0));
        Assert.True(RunOutcome.HasImportWarnings(3, 0, 0, 1));
    }

    [Fact]
    public void H2_AllDynamicLabelsResolveInBothLanguages()
    {
        var labels = StudioStrings.Labels.ToDictionary(label => label.Key);
        var xamlFiles = MainAndViewXamlFiles().Append(Path.Combine(DesktopDir(), "ExtractionWindow.xaml"));
        foreach (var file in xamlFiles)
        {
            foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(
                File.ReadAllText(file), @"\{DynamicResource (Ui\w+)\}"))
            {
                var label = labels[match.Groups[1].Value];
                Assert.False(string.IsNullOrWhiteSpace(label.Arabic));
                Assert.False(string.IsNullOrWhiteSpace(label.English));
                Assert.DoesNotMatch("[ء-ي]", label.English);
            }
        }
    }

    [Theory]
    [InlineData("azure")]
    [InlineData("openai-compatible")]
    public void FullyRoutedTeamCanUseAnExplicitProfile(string provider)
    {
        var primary = new ProviderOptions(provider, "", "");
        var profiles = new Dictionary<string, ProviderOptions> { ["local"] = Local };
        var settings = new TeamSettings(TranslatorProfile: "local", ReviewerProfile: "local", SupervisorProfile: "local");
        var effective = ProviderReadiness.TeamConnection(primary, settings, profiles);
        ProviderReadiness.CheckRoutes(effective, settings, profiles, 1, true);
        Assert.Equal(Local.Model, effective.Model);
        Assert.Same(primary, ProviderReadiness.TeamConnection(primary, new TeamSettings(), profiles));
    }

    [Fact]
    public void H5_ZeroWorkersDoNotRequireAnUnusedRemoteKey()
    {
        ProviderReadiness.CheckRoutes(Remote, new TeamSettings(), new Dictionary<string, ProviderOptions>(), 0, false);
    }
    [Fact]
    public void H1_FileNoticesRespectNavigationAndLanguageChanges()
    {
        Assert.Contains("notificationVersion", Source("MainWindow.Files.cs"));
    }

    [Fact]
    public void H6_EnglishProviderErrorsKeepTheirCause()
    {
        bool previous = StudioStrings.English;
        try
        {
            StudioStrings.English = true;
            Assert.Contains("timed out after 90 seconds", StudioStrings.Error(new TimeoutException("انتهت مهلة انتظار استجابة الخادم (90 ثانية).")));
            Assert.Contains("Provider request failed", StudioStrings.Diagnostic("خطأ HTTP 503"));
            Assert.Contains("quota", StudioStrings.Diagnostic("تعذّر جلب النماذج (HTTP 429 · openai). حدود الفوترة"));
            Assert.Contains("invalid HTTP", StudioStrings.Diagnostic("أعاد خادم المزوّد استجابة HTTP غير صالحة."));
            Assert.Contains("المجلد", StudioStrings.Diagnostic("الوجهة السابقة: المجلد"));
            Assert.Contains("JSON", StudioStrings.Error(new System.Text.Json.JsonException("payload")));
        }
        finally { StudioStrings.English = previous; }
    }

    [Fact]
    public void H2_TrialRecoveryKeepsItsMeaningInEnglish()
    {
        bool previous = StudioStrings.English;
        try
        {
            StudioStrings.English = true;
            Assert.Equal("Launching Demo via Steam", StudioStrings.Diagnostic("جارٍ تشغيل Demo عبر Steam"));
            Assert.Contains("Restored", StudioStrings.Diagnostic("استُعيدت ملفات Demo الأصلية بعد التجربة السابقة."));
            Assert.DoesNotContain("TrialRecoveryStatus.Text = message", Source("MainWindow.xaml.cs"));
            Assert.DoesNotContain("TrialRecoveryStatus.Text = message", Source("MainWindow.Build.cs"));
            Assert.Contains("TrialRecoveryStatus.Text = StudioStrings.Diagnostic(message);", Source("MainWindow.Build.cs"));
        }
        finally { StudioStrings.English = previous; }
    }

    [Fact]
    public void H4_ResumeAndMemoryPreflightGuardActualRequests()
    {
        var runs = Source("MainWindow.TeamRuns.cs");
        var monitor = Source("MainWindow.TeamMonitor.cs");
        Assert.Contains("RequiresSavedReviewer", runs);
        Assert.Contains("(plan with { Settings = effective }).UseSupervisor", monitor);
        Assert.Contains("ProjectStore.OpenReadOnly(path)", runs);
        Assert.Contains("OpenExistingReadOnly()", runs);
    }

    [Fact]
    public void M03_IcuAvailabilityGuardThrowsLocalizedArabicAndEnglishDiagnostic()
    {
        var oldWin = Assert.Throws<PlatformNotSupportedException>(() =>
            ArabicTextEngine.EnsureIcuAvailable(isWindows: true, isWindows1903OrLater: false, () => true));
        Assert.Equal(ArabicTextEngine.IcuUnavailableMessage, oldWin.Message);

        var missingIcu = Assert.Throws<PlatformNotSupportedException>(() =>
            ArabicTextEngine.EnsureIcuAvailable(isWindows: true, isWindows1903OrLater: true, () => false));
        Assert.Equal(ArabicTextEngine.IcuUnavailableMessage, missingIcu.Message);

        ArabicTextEngine.EnsureIcuAvailable(isWindows: true, isWindows1903OrLater: true, () => true);

        bool previous = StudioStrings.English;
        try
        {
            StudioStrings.English = false;
            Assert.Equal(ArabicTextEngine.IcuUnavailableMessage, StudioStrings.Error(missingIcu));

            StudioStrings.English = true;
            string english = StudioStrings.Error(missingIcu);
            Assert.Contains("Windows 10 version 1903", english, StringComparison.Ordinal);
            Assert.Contains("icu.dll", english, StringComparison.Ordinal);
        }
        finally { StudioStrings.English = previous; }
    }

    [Fact]
    public void MixedFileAutoExclusionAdvisoryTranslatesAccuratelyInEnglish()
    {
        bool previous = StudioStrings.English;
        try
        {
            StudioStrings.English = true;
            string mixed = StudioStrings.Diagnostic(
                "استُبعد تلقائياً كملف مختلط (محتوى مختلط (60% قيم/حقول تقنية و 40% نصوص بشرية)) — يمكنك معاينته وتفعيل نصوصه البشرية فقط من تبويب «الملفات».");
            Assert.Contains("Auto-excluded as a mixed file", mixed, StringComparison.Ordinal);
            Assert.Contains("AI Scout", mixed, StringComparison.Ordinal);
            Assert.DoesNotContain("permissions", mixed, StringComparison.OrdinalIgnoreCase);

            string tech = StudioStrings.Diagnostic(
                "استُبعد تلقائياً كملف تقني/برمجي (بيانات تقنية) — يمكنك تفعيله من تبويب «الملفات» إذا أردت ترجمته.");
            Assert.Contains("Auto-excluded as a technical", tech, StringComparison.Ordinal);
        }
        finally { StudioStrings.English = previous; }
    }

    [Fact]
    public void FontPreviewCacheIsolatesEachFontIntoItsOwnPerHashSubdirectory()
    {
        string cacheRoot = Path.Combine(Path.GetTempPath(), "locara-font-cache-unit");
        byte[] fontA = "synthetic-font-bytes-A"u8.ToArray();
        byte[] fontB = "synthetic-font-bytes-B"u8.ToArray();

        string pathA = FontPreviewCacheHelper.ResolveIsolatedCachePath(cacheRoot, fontA, null);
        string pathB = FontPreviewCacheHelper.ResolveIsolatedCachePath(cacheRoot, fontB, @"C:\custom\MyFont.OTF");

        string? dirA = Path.GetDirectoryName(pathA);
        string? dirB = Path.GetDirectoryName(pathB);
        Assert.NotNull(dirA);
        Assert.NotNull(dirB);
        Assert.NotEqual(cacheRoot, dirA);
        Assert.NotEqual(cacheRoot, dirB);
        Assert.NotEqual(dirA, dirB);
        Assert.Equal("font.ttf", Path.GetFileName(pathA));
        Assert.Equal("font.otf", Path.GetFileName(pathB));
        Assert.Equal(cacheRoot, Path.GetDirectoryName(dirA));
        Assert.Equal(cacheRoot, Path.GetDirectoryName(dirB));
        Assert.Contains("Fonts.GetFontFamilies(dirUri)", Source("MainWindow.Fonts.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public void AllEngineAndCapabilityDeploymentSummariesTranslateAccuratelyInBothLanguages()
    {
        string[] forbiddenFallbacks =
        [
            "Review the operation details before retrying.",
            "Check the file format, folder, permissions",
            "Verify the recorded installation destination and backup"
        ];

        bool previous = StudioStrings.English;
        try
        {
            // Every built-in engine profile should have Arabic prose in Arabic mode.
            StudioStrings.English = false;
            foreach (var profile in Engines.All)
            {
                string ar = StudioStrings.Diagnostic(profile.Deployment);
                Assert.Matches("[ء-ي]", ar);
            }

            // Every engine profile, dynamic capability message, and Source/Creation advisor note must translate cleanly in English mode.
            StudioStrings.English = true;
            var samples = Engines.All.Select(p => p.Deployment).Concat(
            [
                "لعبة Unity بنظام I2 Localization (داخل data.unity3d / resources.assets) — يقرأ Locara جميع النصوص ويحقن الخط العربي الاحتياطي وتشكيل العربية تلقائياً مع تجربة Steam والتثبيت المباشر.",
                "لعبة Unity Localization (.bundle) — يقرأ Locara جداول النصوص مباشرة ويعيد بناء الحزمة مع مزامنة فهرس Addressables (catalog.bin/catalog.json) وحقن الخط العربي الاحتياطي (TextMeshPro) عند توفره.",
                "لعبة Unreal Engine 4/5 — يقرأ Locara نصوص .locres وجداول StringTable (.uasset) مباشرة من حزم .pak ويولّد حزمة تعديل جاهزة (*_Locara_P.pak) أو يحدّث حزم UE5 IoStore مع التثبيت المباشر وتجربة Steam.",
                "لعبة Godot مثبّتة عبر Steam — تجربة مباشرة عبر Steam مع حفظ الأصل واستعادته تلقائياً، أو تثبيت دائم بضغطة زر.",
                "لعبة GameMaker بملفات ترجمة خارجية — يدعم Locara الترجمة والتثبيت الموثّق وتجربة Steam المباشرة.",
                "يحتوي المجلد على حزم ثنائية مخصّصة (data.pack، audio.arc) بلا ملفات ترجمة مفتوحة — يُرجّح أن اللعبة تستخدم محركاً خاصاً.",
                "صدّر الموارد المعاد بناؤها أو ثبّتها مباشرة داخل اللعبة. افتح إعداد الاستخراج لاختيار الحقول أو الأعمدة.",
                "تجهيز عربي تلقائي (تشكيل ICU والتفاف ذكي للأسطر + حقن خطك المختار في TextMeshPro Fallback عند توفره، مع خيار إيقاف التشكيل للألعاب الداعمة لـ RTL أصلياً).",
                "يدعم Unreal Engine العرض العربي واتجاه RTL أصلياً عبر HarfBuzz/ICU (تُكتب النصوص بترميز UTF-16LE المنطقي دون حاجة لتشكيل مسبق)."
            ]).ToList();

            var sourceAdvice = DeploymentAdvisor.Analyze(new SourceCapability("source", "", true, true, GameLaunch.None, "", ""),
                [new FileQualitySummary("resource/ui_english.txt", "source-kv1", 4, 4, 0, 0, 4, 0, 0.0, FileQualityVerdict.Translatable, "", [], true, 4)]);
            var sourceAdviceEmpty = DeploymentAdvisor.Analyze(new SourceCapability("source", "", false, false, GameLaunch.None, "", ""), []);
            var creationAdvice = DeploymentAdvisor.Analyze(new SourceCapability("creation", "", true, true, GameLaunch.None, "", ""),
                [new FileQualitySummary("Strings/mod_english.strings", "creation-strings", 4, 4, 0, 0, 4, 0, 0.0, FileQualityVerdict.Translatable, "", [], true, 4)]);
            var creationAdviceEmpty = DeploymentAdvisor.Analyze(new SourceCapability("creation", "", false, false, GameLaunch.None, "", ""), []);
            Assert.Equal("source-kv1-loose", sourceAdvice.Strategy);
            Assert.Equal("source-kv1-loose", sourceAdviceEmpty.Strategy);
            Assert.Equal("creation-strings-utf8", creationAdvice.Strategy);
            Assert.Equal("creation-strings-utf8", creationAdviceEmpty.Strategy);
            samples.AddRange(sourceAdvice.Notes);
            samples.AddRange(sourceAdviceEmpty.Notes);
            samples.AddRange(creationAdvice.Notes);
            samples.AddRange(creationAdviceEmpty.Notes);

            foreach (string sample in samples)
            {
                string en = StudioStrings.Diagnostic(sample);
                Assert.DoesNotMatch("[ء-ي]", en);
                foreach (string bad in forbiddenFallbacks)
                    Assert.DoesNotContain(bad, en, StringComparison.OrdinalIgnoreCase);
            }
        }
        finally { StudioStrings.English = previous; }
    }

    [Fact]
    public void Wave1DiscoverabilityLinksExistInMainWindowAndGuidedWorkflow()
    {
        string xaml = string.Join(Environment.NewLine, MainAndViewXamlFiles().Select(File.ReadAllText));
        Assert.Contains("x:Name=\"RoutingRoleModelsButton\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"SetupRoleModelsButton\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"LoreWorldMemoryButton\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"ExportEvidenceButton\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"GuidedSharePlayer\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Tag=\"roles\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Tag=\"evidence\"", xaml, StringComparison.Ordinal);

        string guide = Source("MainWindow.Guided.cs");
        foreach (string link in new[] { "\"Memory\"", "\"Benchmark\"", "\"ChatBridge\"", "\"PlayerShare\"" })
            Assert.Contains(link, guide, StringComparison.Ordinal);
    }

    [Fact]
    public void OpenReadOnlySetsBusyTimeoutAndSafelyReadsCapabilitiesAndInstallationOverview()
    {
        using var ws = new TempWorkspace();
        string gameDir = Directory.CreateDirectory(ws.PathOf("game")).FullName;
        File.WriteAllText(Path.Combine(gameDir, "ui.json"), "{\"title\":\"Start\"}");
        string projectDir = ws.PathOf("proj");
        using (var rw = ProjectStore.Create(projectDir, "ReadOnlyCheck", gameDir))
            new ProjectService(rw).Scan();

        using var ro = ProjectStore.OpenReadOnly(projectDir);
        Assert.True(ro.IsReadOnly);
        int busyTimeout = ro.Query("PRAGMA busy_timeout", r => r.GetInt32(0)).Single();
        Assert.True(busyTimeout > 0);

        var service = new ProjectService(ro);
        service.EnsureCatalogSelected();
        var caps = service.Capabilities();
        Assert.True(caps.CanRead);
        var overview = InstallationOverview.Read(ro);
        Assert.Equal("generic", overview.Engine);
        var qa = PreBuildQaGate.Evaluate(ro);
        Assert.Equal(1, qa.UntranslatedUnits.Count);
    }
}
