using Locara.Core;
using Locara.Desktop;
using System.Xml.Linq;
using Xunit;

namespace Locara.Checks;

public sealed class StudioRemediationTests
{
    private static string Source(string file)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "Locara.slnx"))) root = root.Parent;
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "Locara.Desktop", file));
    }

    [Fact]
    public void H1_StatusIsExplicitAndClearedOnNavigation()
    {
        Assert.DoesNotContain("Status.Text ==", Source("MainWindow.xaml.cs"));
        Assert.Contains("ClearNotification()", Source("MainWindow.Overview.cs"));
        Assert.Contains("NoticeKind.Warning", Source("MainWindow.xaml.cs"));
    }

    [Fact]
    public void H2_SecondaryWindowsUseActiveLanguage()
    {
        foreach (var name in new[] { "ChatBridge", "ReviewExchange", "PatchImport", "SourcePicker", "ScoutPlan", "TeamSetup" })
            Assert.Contains("StudioStrings", Source(name + "Window.cs"));
        Assert.DoesNotMatch("[ء-ي]", Source("ExtractionWindow.xaml"));
    }

    [Fact]
    public void H3_ArabicDataIsIndependentOfChromeDirection()
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var nodes = XDocument.Parse(Source("MainWindow.xaml")).Descendants().ToList();
        foreach (var node in nodes.Where(n => ((string?)n.Attribute(x + "Name"))?.StartsWith("FontPreview", StringComparison.Ordinal) == true
            || (string?)n.Attribute("Text") is "{Binding TargetPreview}" or "{Binding Value}" or "{Binding Target, UpdateSourceTrigger=PropertyChanged}"))
            Assert.Equal((string?)node.Attribute("Text") == "{Binding TargetPreview}" ? "{Binding TargetDirection}" : "RightToLeft", (string?)node.Attribute("FlowDirection"));
        Assert.DoesNotContain(nodes, n => (string?)n.Attribute("TextAlignment") == "Right" && (string?)n.Attribute(x + "Name") != "InspectorLivePreviewText");
    }

    [Fact]
    public void H4_ValidateBeforeAnyWriteOrReplacement()
    {
        var team = Source("MainWindow.Team.cs");
        var start = team[team.IndexOf("private async Task StartUnifiedTranslationCore()", StringComparison.Ordinal)..];
        int check = start.IndexOf("TryPrepareTeam(", StringComparison.Ordinal);
        Assert.True(check > 0);
        foreach (string step in new[] { "SaveEdits()", "ConfirmReplacingSession()", "PrefillProject(", "projSettings.UseSharedMemoryPrefill =" })
            Assert.True(check < start.IndexOf(step, StringComparison.Ordinal), step);
    }

    [Fact]
    public void H5_SaveConnectionIsIndependentOfRunBudget()
    {
        string code = Source("MainWindow.Translation.cs").Split("private void SaveProvider(")[1].Split("private ")[0];
        Assert.Contains("ReadConnection(", code);
        Assert.DoesNotContain("ReadProvider(", code);
    }

    [Theory]
    [InlineData("MainWindow.Games.cs")]
    [InlineData("MainWindow.Translation.cs")]
    [InlineData("MainWindow.xaml.cs")]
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
        foreach (var file in new[] { "MainWindow.xaml", "ExtractionWindow.xaml" })
        {
            foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(
                Source(file), @"\{DynamicResource (Ui\w+)\}"))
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
        }
        finally { StudioStrings.English = previous; }
    }

    [Fact]
    public void H4_ResumeAndMemoryPreflightGuardActualRequests()
    {
        var team = Source("MainWindow.Team.cs");
        Assert.Contains("RequiresSavedReviewer", team);
        Assert.Contains("(plan with { Settings = effective }).UseSupervisor", team);
        Assert.Contains("ProjectStore.OpenReadOnly(path)", team);
        Assert.Contains("OpenExistingReadOnly()", team);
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
}
