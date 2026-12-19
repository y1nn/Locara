using System.Security.Cryptography;
using System.Text;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class GameCompatibilityTests
{
    [Theory]
    [InlineData("unity", "Game.exe")]
    [InlineData("gamemaker", "Game.exe")]
    [InlineData("unreal", "Game/Binaries/Win64/Game-Win64-Shipping.exe")]
    public void ScansAndRemembersExecutableChanges(string engine, string relative)
    {
        using var ws = new TempWorkspace();
        string source = ws.PathOf("game");
        string path = Path.Combine(source, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        byte[] data = new byte[256 * 1024 + 128];
        Encoding.Unicode.GetBytes("ProtoAnimatedText").CopyTo(data, 256 * 1024 - 5);
        File.WriteAllBytes(path, data);
        using var project = Create(ws, source, engine);

        var initial = Assert.IsType<UnrealReport>(UnrealCompatibility.Read(project, default, checkLibraries: false));
        var binary = Assert.Single(initial.Files);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(data)), binary.Sha256);
        Assert.Contains("ProtoAnimatedText", binary.Signals);
        Assert.False(initial.Changed);

        data[0]++;
        File.WriteAllBytes(path, data);
        Assert.False(Assert.IsType<UnrealReport>(UnrealCompatibility.Read(project, default, false)).Changed);
        UnrealCompatibility.Remember(project, initial);
        Assert.True(Assert.IsType<UnrealReport>(UnrealCompatibility.Read(project, default, false)).Changed);

        File.Delete(path);
        var missing = Assert.IsType<UnrealReport>(UnrealCompatibility.Read(project, default, false));
        Assert.Empty(missing.Files);
        Assert.True(missing.Changed);
    }

    [Fact]
    public void DoesNotScanTheParentOfAnIndividualSourceFile()
    {
        using var ws = new TempWorkspace();
        string source = ws.PathOf("data.win");
        File.WriteAllText(source, "source");
        File.WriteAllText(ws.PathOf("Unrelated.exe"), "AnimatedText");
        using var project = Create(ws, source, "gamemaker");

        Assert.Null(UnrealCompatibility.Read(project, default, false));
    }

    [Fact]
    public void FindsIdenticalExecutablesUnderRenamedProjectSources()
    {
        using var ws = new TempWorkspace();
        string active = ws.PathOf("game");
        string copy = ws.PathOf("copy");
        string unrelated = ws.PathOf("unrelated");
        foreach (string folder in new[] { active, copy, unrelated })
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "Game.exe"), folder == unrelated ? "DifferentText" : "TypewriterText");
        }
        using var project = Create(ws, active, "godot");
        var report = Assert.IsType<UnrealReport>(
            UnrealCompatibility.Read(project, default, false, [unrelated, copy, active, copy]));
        Assert.Equal([copy], report.Alternatives);
        Assert.Contains("TypewriterText", report.Signals);
    }

    [Fact]
    public void TooManyExecutablesPreventsRememberingAPartialFingerprint()
    {
        using var ws = new TempWorkspace();
        string source = ws.PathOf("game");
        Directory.CreateDirectory(source);
        for (int i = 0; i < 13; i++) File.WriteAllText(Path.Combine(source, $"Game{i}.exe"), "sample");
        using var project = Create(ws, source, "unity");

        var report = Assert.IsType<UnrealReport>(UnrealCompatibility.Read(project, default, false));
        Assert.True(report.Incomplete);
        Assert.Equal(12, report.Files.Length);
        Assert.Throws<InvalidOperationException>(() => UnrealCompatibility.Remember(project, report));
    }

    private static ProjectStore Create(TempWorkspace ws, string source, string engine)
    {
        var project = ProjectStore.Create(ws.PathOf("project"), "Compatibility tests", source);
        var settings = new ProjectSettings(project) { ScannedEngine = engine, ScannedSource = source };
        settings.TouchScanVersion();
        return project;
    }
}
