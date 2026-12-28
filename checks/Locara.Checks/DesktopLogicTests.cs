using Locara.Core;
using Locara.Desktop;
using Xunit;

namespace Locara.Checks;

public sealed class DesktopLogicTests
{
    private static string DesktopSource(string file)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "Locara.slnx"))) root = root.Parent;
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "Locara.Desktop", file));
    }

    [Fact]
    public void ThemePaletteDarkAndLightHaveIdenticalKeysValidHexAndReadableContrast()
    {
        var darkKeys = ThemePalette.Dark.Select(p => p.Key).ToList();
        var lightKeys = ThemePalette.Light.Select(p => p.Key).ToList();

        Assert.Equal(darkKeys.Count, darkKeys.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(lightKeys.Count, lightKeys.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(new HashSet<string>(darkKeys, StringComparer.Ordinal), new HashSet<string>(lightKeys, StringComparer.Ordinal));

        string[] requiredKeys =
        [
            "BgCanvas", "BgSurface", "MenuBg", "MenuHoverBg", "MenuSelectedBg",
            "TextPrimary", "TextSecondary", "Accent", "OnAccent", "HudBg", "HudText"
        ];
        foreach (string key in requiredKeys)
            Assert.Contains(key, darkKeys);

        foreach (bool dark in new[] { true, false })
        {
            var map = ThemePalette.For(dark).ToDictionary(p => p.Key, p => p.Hex, StringComparer.Ordinal);
            foreach (var (_, hex) in map)
                _ = ThemePalette.ParseHex(hex);

            var titleBar = ThemePalette.TitleBarFor(dark);
            _ = ThemePalette.ParseHex(titleBar.Caption);
            _ = ThemePalette.ParseHex(titleBar.Text);
            _ = ThemePalette.ParseHex(titleBar.Border);

            string mode = dark ? "Dark" : "Light";
            Assert.True(ThemePalette.ContrastRatio(map["TextPrimary"], map["BgCanvas"]) >= 4.5, $"{mode} TextPrimary/BgCanvas");
            Assert.True(ThemePalette.ContrastRatio(map["TextPrimary"], map["BgSurface"]) >= 4.5, $"{mode} TextPrimary/BgSurface");
            Assert.True(ThemePalette.ContrastRatio(map["TextSecondary"], map["BgSurface"]) >= 4.5, $"{mode} TextSecondary/BgSurface");
            Assert.True(ThemePalette.ContrastRatio(map["OnAccent"], map["Accent"]) >= 4.5, $"{mode} OnAccent/Accent");
            Assert.True(ThemePalette.ContrastRatio(map["HudText"], map["HudBg"]) >= 4.5, $"{mode} HudText/HudBg");
            Assert.True(ThemePalette.ContrastRatio(titleBar.Text, titleBar.Caption) >= 4.5, $"{mode} TitleBar Text/Caption");
        }

        Assert.Throws<FormatException>(() => ThemePalette.ParseHex("not-a-color"));
    }

    [Fact]
    public void StudioViewFormattingLocalizesRecentProjectsLoreAndInstallStatusCleanly()
    {
        var missing = new RecentProjectSummary("proj", "MyGame", "", "", 0, 0, 0, Exists: false);
        var missingAr = StudioViewFormatting.FormatRecentProject(missing, english: false);
        var missingEn = StudioViewFormatting.FormatRecentProject(missing, english: true);
        Assert.Equal("proj", missingAr.SourceDisplay);
        Assert.Equal("مشروع", missingAr.EngineBadge);
        Assert.Equal("Project", missingEn.EngineBadge);
        Assert.Equal("Folder unavailable", missingEn.StatsText);
        Assert.DoesNotMatch("[ء-ي]", missingEn.StatsText);

        var awaiting = new RecentProjectSummary("proj", "MyGame", "src", "unity", 0, 0, 0, Exists: true);
        Assert.Equal("UNITY", StudioViewFormatting.FormatRecentProject(awaiting, english: true).EngineBadge);
        Assert.Equal("Awaiting scan", StudioViewFormatting.FormatRecentProject(awaiting, english: true).StatsText);
        Assert.Equal("بانتظار فحص النصوص", StudioViewFormatting.FormatRecentProject(awaiting, english: false).StatsText);

        var active = new RecentProjectSummary("proj", "MyGame", "src", "godot", 10, 5, 2, Exists: true);
        var activeEn = StudioViewFormatting.FormatRecentProject(active, english: true);
        Assert.Equal(50.0, activeEn.ProgressPercent, 3);
        Assert.Contains("5 / 10 translated", activeEn.StatsText, StringComparison.Ordinal);
        Assert.Contains("2 approved", activeEn.StatsText, StringComparison.Ordinal);
        Assert.DoesNotMatch("[ء-ي]", activeEn.StatsText);
        Assert.Contains("تُرجم 5 من 10", StudioViewFormatting.FormatRecentProject(active, english: false).StatsText, StringComparison.Ordinal);

        Assert.Equal("Waiting", StudioViewFormatting.FormatLoreBadge("", 0, english: true));
        Assert.Equal("في الانتظار", StudioViewFormatting.FormatLoreBadge("", 0, english: false));
        Assert.Equal("Ready (3 terms)", StudioViewFormatting.FormatLoreBadge("", 3, english: true));
        Assert.Equal("3 terms found", StudioViewFormatting.FormatLoreDetail("", 3, english: true));
        Assert.Equal("Custom brief", StudioViewFormatting.FormatLoreDetail("Custom brief", 3, english: true));
        Assert.DoesNotMatch("[ء-ي]", StudioViewFormatting.FormatLoreDetail("", 0, english: true));

        Assert.DoesNotMatch("[ء-ي]", StudioViewFormatting.FormatDirectInstallModifiedTitle(2, 5, english: true));
        Assert.DoesNotMatch("[ء-ي]", StudioViewFormatting.FormatDirectInstallModifiedDetail("game", english: true));
        Assert.DoesNotMatch("[ء-ي]", StudioViewFormatting.FormatDirectInstallActiveTitle(5, english: true));
        Assert.DoesNotMatch("[ء-ي]", StudioViewFormatting.FormatDirectInstallActiveDetail("2026-12-28 08:00", "game", "", english: true));
        Assert.Matches("[ء-ي]", StudioViewFormatting.FormatDirectInstallModifiedTitle(2, 5, english: false));
        Assert.Matches("[ء-ي]", StudioViewFormatting.FormatDirectInstallActiveTitle(5, english: false));
    }

    [Fact]
    public void ToggleLanguageRefreshesEmptyStateCardsWhenNoProjectIsOpen()
    {
        string code = DesktopSource("MainWindow.Language.cs");
        int elseIdx = code.IndexOf("else\n        {", StringComparison.Ordinal);
        if (elseIdx < 0) elseIdx = code.IndexOf("else\r\n        {", StringComparison.Ordinal);
        Assert.True(elseIdx > 0, "Expected explicit else branch for projectPath == null in ToggleLanguage.");

        string emptyBranch = code[elseIdx..];
        Assert.Contains("ResetPreRunCostEstimateUi(", emptyBranch, StringComparison.Ordinal);
        Assert.Contains("ResetQaGateUi();", emptyBranch, StringComparison.Ordinal);
        Assert.Contains("RefreshDirectInstallStatus();", emptyBranch, StringComparison.Ordinal);
        Assert.Contains("UpdateIdleMonitor(null, 0, null);", emptyBranch, StringComparison.Ordinal);
        Assert.Contains("StudioViewFormatting.FormatLoreBadge(", emptyBranch, StringComparison.Ordinal);
    }
}
