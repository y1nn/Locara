using System.Security.Cryptography;
using System.Text;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class ProjectPrivacyTests
{
    [Fact]
    public void SessionKeyIsVisibleAcrossConnectionsButNeverSavedOrSharedWithOtherSources()
    {
        using var ws = new TempWorkspace();
        string first = Directory.CreateDirectory(ws.PathOf("first")).FullName;
        string second = Directory.CreateDirectory(ws.PathOf("second")).FullName;
        using var project = ProjectStore.Create(ws.PathOf("project"), "p", first);
        string key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var settings = new ProjectSettings(project);
        settings.SetUnrealAesKeyForSession(key);
        using (var other = new ProjectStore(project.DirectoryPath))
            Assert.Equal(key, new ProjectSettings(other).UnrealAesKey);
        Assert.False(settings.HasSavedUnrealAesKey);
        project.ChangeSource(second);
        Assert.Empty(settings.UnrealAesKey);
        project.ChangeSource(first);
        Assert.Equal(key, settings.UnrealAesKey);
        ProjectSettings.ForgetSessionKeys(project.DirectoryPath);
        Assert.Empty(settings.UnrealAesKey);
    }

    [Fact]
    public void FailedLegacyKeyMigrationRollsBackBothSettings()
    {
        using var ws = new TempWorkspace();
        using var project = ProjectStore.Create(ws.PathOf("p"), "p", Directory.CreateDirectory(ws.PathOf("a")).FullName);
        string previous = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        project.Set(ProjectSettings.UnrealAesKeySetting, previous);
        project.Execute("""
            CREATE TEMP TRIGGER fail_removal BEFORE DELETE ON settings WHEN OLD.key='unreal_aes_key'
            BEGIN SELECT RAISE(ABORT,'stop'); END;
            """);
        var settings = new ProjectSettings(project);
        Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() =>
            settings.UnrealAesKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
        Assert.Equal(previous, settings.UnrealAesKey);
        Assert.Empty(project.Get(ProjectSettings.UnrealAesKeySetting + ":" + settings.SourceScope));
    }

    [Fact]
    public void CleanBackupExcludesLegacyAndScopedKeysAndPreservesSourceAndSchema()
    {
        using var ws = new TempWorkspace();
        string first = Directory.CreateDirectory(ws.PathOf("first")).FullName;
        string second = Directory.CreateDirectory(ws.PathOf("second")).FullName;
        using var project = ProjectStore.Create(ws.PathOf("project"), "p", first);
        var settings = new ProjectSettings(project);
        string legacy = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        string other = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        project.Set(ProjectSettings.UnrealAesKeySetting, legacy);
        Assert.Equal(legacy, settings.UnrealAesKey);
        project.Backup(ws.PathOf("legacy"));
        project.ChangeSource(second);
        Assert.Empty(settings.UnrealAesKey);
        settings.UnrealAesKey = other;
        project.Backup(ws.PathOf("clean"));
        project.Backup(ws.PathOf("full"), includeSecrets: true);
        Assert.Equal(other, settings.UnrealAesKey);
        foreach (string name in new[] { "clean", "legacy" })
        {
            foreach (string file in Directory.GetFiles(ws.PathOf(name)))
            {
                byte[] data = File.ReadAllBytes(file);
                Assert.False(data.AsSpan().IndexOf(Encoding.UTF8.GetBytes(legacy)) >= 0);
                Assert.False(data.AsSpan().IndexOf(Encoding.UTF8.GetBytes(other)) >= 0);
            }
            using var copy = new ProjectStore(ws.PathOf(name));
            Assert.Empty(new ProjectSettings(copy).UnrealAesKey);
            Assert.Equal(6, copy.Query("PRAGMA user_version", r => r.GetInt32(0)).Single());
            Assert.Equal("wal", copy.Query("PRAGMA journal_mode", r => r.GetString(0)).Single());
        }
        using var full = new ProjectStore(ws.PathOf("full"));
        Assert.Equal(other, new ProjectSettings(full).UnrealAesKey);
        full.ChangeSource(first);
        Assert.Equal(legacy, new ProjectSettings(full).UnrealAesKey);
    }

    [Fact]
    public void SourceSwitchInvalidatesDiagnosticsAndReviewRejectsOversizeBeforeParsing()
    {
        using var ws = new TempWorkspace();
        using var project = ProjectStore.Create(ws.PathOf("p"), "p", Directory.CreateDirectory(ws.PathOf("a")).FullName);
        var settings = new ProjectSettings(project);
        settings.WriteScanErrors([new("file", "error")]);
        settings.WriteScanAdvisories([new("file", "hint")]);
        project.ChangeSource(Directory.CreateDirectory(ws.PathOf("b")).FullName);
        Assert.Empty(settings.ReadScanErrors());
        Assert.Empty(settings.ReadScanAdvisories());
        string file = ws.PathOf("large.csv");
        using (var stream = File.Create(file)) stream.SetLength(64L * 1024 * 1024 + 1);
        Assert.Contains("64", Assert.Throws<InvalidDataException>(() => new ReviewExchange(project).Preview(file)).Message);
    }
}
