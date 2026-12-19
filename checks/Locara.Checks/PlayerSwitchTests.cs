using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class PlayerSwitchTests : IDisposable
{
    private readonly TempWorkspace workspace = new();
    private readonly string folder, game, englishFile, frenchFile, cache;
    private readonly byte[] english, french;
    private readonly IReadOnlyList<PlayerManifest> options;

    public PlayerSwitchTests()
    {
        game = workspace.PathOf("game");
        cache = workspace.PathOf("cache");
        folder = workspace.PathOf("package");
        englishFile = workspace.PathOf("game", "locales", "en", "strings.json");
        frenchFile = workspace.PathOf("game", "locales", "fr", "strings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(englishFile)!);
        Directory.CreateDirectory(Path.GetDirectoryName(frenchFile)!);
        File.WriteAllText(englishFile, """{"greet":"Hello there, traveler!"}""");
        File.WriteAllText(frenchFile, """{"greet":"Bonjour, voyageur !"}""");
        english = File.ReadAllBytes(englishFile);
        french = File.ReadAllBytes(frenchFile);
        using var store = ProjectStore.Create(workspace.PathOf("project"), "Demo", game);
        var service = new ProjectService(store);
        service.Scan();
        var unit = Assert.Single(store.Units());
        unit.Target = "مرحبًا أيها المسافر!";
        store.Save(unit, true);
        using var installer = new MemoryStream([1]);
        using var license = new MemoryStream([2]);
        using var notices = new MemoryStream([3]);
        string zip = service.CreatePlayerPackage(workspace.Root, "Demo", "", new(installer, license, notices),
            [service.PreviewPlayerLanguage(""), service.PreviewPlayerLanguage("fr")]);
        ZipFile.ExtractToDirectory(zip, folder);
        options = PlayerPackage.ReadOptions(folder);
    }

    private PlayerInstallation Player(Func<string, long>? free = null) =>
        new(folder, game, cache, free ?? (_ => long.MaxValue));

    [Fact]
    public void ConfirmedSwitchBothWaysThenRestoreExactOriginals()
    {
        var player = Player();
        Assert.Equal(1, player.Install(options[0]));
        var choice = player.Inspect(options[1]);
        Assert.Equal("", choice.InstalledLocale);
        Assert.Equal("", choice.SwitchFrom?.TargetLocale);
        Assert.Throws<PlayerInstallException>(() => player.Install(options[1]));
        Assert.Throws<PlayerInstallException>(() => player.Switch(options[1], options[1]));
        Assert.Equal(1, player.Switch(options[1], choice.SwitchFrom!));
        Assert.Equal(PlayerIssue.AlreadyInstalled, Player().Inspect(options[1]).Issue);
        Assert.Equal(english, File.ReadAllBytes(englishFile));
        Assert.Equal(options[1].Changes[0].LocalizedHash, PackageInstaller.FileHash(frenchFile));

        choice = player.Inspect(options[0]);
        Assert.Equal("fr", choice.SwitchFrom?.TargetLocale);
        Assert.Equal(1, player.Switch(options[0], choice.SwitchFrom!));
        Assert.Equal(PlayerIssue.AlreadyInstalled, Player().Inspect(options[0]).Issue);
        Assert.Equal(french, File.ReadAllBytes(frenchFile));
        Assert.Equal(1, player.Restore());
        Assert.Equal(english, File.ReadAllBytes(englishFile));
        Assert.Equal(french, File.ReadAllBytes(frenchFile));
    }

    [Fact]
    public void DifferentPackageWithIdenticalPayloadCannotSwitchReceipt()
    {
        var player = Player();
        player.Install(options[0]);
        foreach (var option in options)
            File.WriteAllBytes(Path.Combine(folder, PlayerPackage.OptionPath(option.OptionIndex), "share.json"),
                JsonSerializer.SerializeToUtf8Bytes(option with { Translator = "Other author" }));

        var different = PlayerPackage.ReadOptions(folder);
        Assert.Null(player.Inspect(different[1]).SwitchFrom);
        Assert.Throws<PlayerInstallException>(() => player.Switch(different[1], different[0]));
        Assert.Equal(options[0].Changes[0].LocalizedHash, PackageInstaller.FileHash(englishFile));
        Assert.Equal(1, player.Restore());
    }

    [Fact]
    public void EarlierMultiLanguageReceiptRemainsEligibleForSwitching()
    {
        var player = Player();
        player.Install(options[0]);
        string state = Assert.Single(Directory.GetDirectories(cache));
        string path = Path.Combine(state, "live-install", "meta.json");
        var metadata = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        Assert.True(metadata.Remove("InstalledLocale"));
        Assert.True(metadata.Remove("PlayerPackageId"));
        File.WriteAllText(path, metadata.ToJsonString());

        var check = player.Inspect(options[1]);
        Assert.Equal("", check.SwitchFrom?.TargetLocale);
        Assert.Equal(1, player.Switch(options[1], check.SwitchFrom!));
        Assert.Equal(1, player.Restore());
        Assert.Equal(english, File.ReadAllBytes(englishFile));
        Assert.Equal(french, File.ReadAllBytes(frenchFile));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FailedRecheckAfterRestoringRollsBackPreviousInstallation(bool cancel)
    {
        Player().Install(options[0]);
        string payload = Path.Combine(folder, PlayerPackage.OptionPath(1), "resources", options[1].Changes[0].Path);
        using var source = new CancellationTokenSource();
        int reads = 0;
        var player = Player(_ =>
        {
            if (++reads == 2 && !cancel) File.WriteAllText(payload, "Damaged payload");
            if (reads == 3 && cancel)
            {
                Assert.Equal(english, File.ReadAllBytes(englishFile));
                source.Cancel();
            }
            return long.MaxValue;
        });
        if (cancel)
            Assert.Throws<OperationCanceledException>(() => player.Switch(options[1], options[0], source.Token));
        else
            Assert.Equal(PlayerIssue.DamagedPackage,
                Assert.Throws<PlayerInstallException>(() => player.Switch(options[1], options[0])).Issue);
        Assert.Equal(PlayerIssue.AlreadyInstalled, Player().Inspect(options[0]).Issue);
        Assert.Equal(options[0].Changes[0].LocalizedHash, PackageInstaller.FileHash(englishFile));
        Assert.Equal(french, File.ReadAllBytes(frenchFile));
        Assert.Equal(1, player.Restore());
        Assert.Equal(english, File.ReadAllBytes(englishFile));
    }

    public void Dispose() => workspace.Dispose();
}
