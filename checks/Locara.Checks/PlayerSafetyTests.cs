using System.Text.Json;
using System.Text.Json.Nodes;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class PlayerSafetyTests : IDisposable
{
    private readonly TempWorkspace workspace = new();
    private const string Original = "Original";
    private const string Localized = "Translated";
    private readonly PlayerManifest first, second;
    private readonly string folder, game, cache;

    public PlayerSafetyTests()
    {
        folder = workspace.PathOf("package");
        game = workspace.PathOf("game");
        cache = workspace.PathOf("cache");
        Directory.CreateDirectory(game);
        foreach (string resource in new[] { "one.json", "two.json", "three.json" })
            File.WriteAllText(Path.Combine(game, resource), Original);
        first = new(1, "Game", "", "Generic", 1, [], [Change("one.json"), Change("two.json")])
        {
            TargetLocale = "", OptionCount = 2
        };
        second = first with { TargetLocale = "fr", OptionIndex = 1, Changes = [Change("three.json")] };
        WriteOption(first);
        WriteOption(second);
    }

    private static PackageChange Change(string path) => new(path,
        Identity.Hash(System.Text.Encoding.UTF8.GetBytes(Original)),
        Identity.Hash(System.Text.Encoding.UTF8.GetBytes(Localized)));

    private string OptionDirectory(PlayerManifest manifest) => Path.Combine(folder, PlayerPackage.OptionPath(manifest.OptionIndex));

    private void WriteOption(PlayerManifest manifest)
    {
        string directory = OptionDirectory(manifest);
        Directory.CreateDirectory(Path.Combine(directory, "resources"));
        foreach (var change in manifest.Changes)
            File.WriteAllText(Path.Combine(directory, "resources", change.Path), Localized);
        File.WriteAllBytes(Path.Combine(directory, "share.json"), JsonSerializer.SerializeToUtf8Bytes(manifest));
    }

    private PlayerInstallation Player() => new(folder, game, cache, _ => long.MaxValue);

    [Fact]
    public void ReorderedIdenticalChangesBlockExportAndNewInstallation()
    {
        var duplicate = second with { Changes = first.Changes.Reverse().ToArray() };
        string zip = workspace.PathOf("translation.zip");
        using var installer = new MemoryStream([1]);
        using var license = new MemoryStream([2]);
        using var notices = new MemoryStream([3]);
        Assert.Throws<AmbiguousPlayerOptionsException>(() =>
            PlayerPackage.WriteOptions(zip, [new(folder, ".", first), new(folder, ".", duplicate)],
                new(installer, license, notices), CancellationToken.None));
        Assert.False(File.Exists(zip));

        WriteOption(duplicate);
        Assert.Throws<AmbiguousPlayerOptionsException>(() => PlayerPackage.ReadOptions(folder));
        var player = Player();
        Assert.Equal(PlayerIssue.AmbiguousOptions, player.Inspect(first).Issue);
        Assert.Equal(PlayerIssue.AmbiguousOptions, Assert.Throws<PlayerInstallException>(() => player.Install(first)).Issue);
        Assert.False(Directory.Exists(cache));
        Assert.Equal(Original, File.ReadAllText(Path.Combine(game, "one.json")));
    }

    [Fact]
    public void AmbiguousPackageWithLegacyReceiptKeepsVerifiedRestoration()
    {
        Player().Install(first);
        string state = Assert.Single(Directory.GetDirectories(cache));
        string path = Path.Combine(state, "live-install", "meta.json");
        var metadata = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        Assert.True(metadata.Remove("InstalledLocale"));
        Assert.True(metadata.Remove("PlayerPackageId"));
        File.WriteAllText(path, metadata.ToJsonString());

        Assert.Equal(PlayerIssue.AlreadyInstalled, Player().Inspect(first).Issue);
        WriteOption(second with { Changes = first.Changes.Reverse().ToArray() });
        var player = Player();
        var check = player.Inspect(first);
        Assert.Equal(PlayerIssue.AmbiguousOptions, check.Issue);
        Assert.True(check.CanRestore);
        Assert.Null(check.SwitchFrom);
        Assert.Null(check.InstalledLocale);
        Assert.True(player.Inspect(null).CanRestore);
        Assert.Equal(2, player.Restore());
        Assert.Equal(Original, File.ReadAllText(Path.Combine(game, "one.json")));
        Assert.Equal(Original, File.ReadAllText(Path.Combine(game, "two.json")));
    }

    [Theory]
    [InlineData(false, "missing", PlayerIssue.MissingPackage)]
    [InlineData(true, "missing", PlayerIssue.MissingPackage)]
    [InlineData(false, "manifest", PlayerIssue.DamagedPackage)]
    [InlineData(true, "manifest", PlayerIssue.DamagedPackage)]
    [InlineData(false, "payload", PlayerIssue.DamagedPackage)]
    [InlineData(true, "payload", PlayerIssue.DamagedPackage)]
    public void MissingOrCorruptPackageKeepsIndependentRecovery(bool installed, string failure, PlayerIssue issue)
    {
        if (installed) Player().Install(first);
        if (failure == "missing") Directory.Move(folder, workspace.PathOf("moved"));
        else if (failure == "manifest") File.WriteAllBytes(Path.Combine(OptionDirectory(first), "share.json"), [0xff]);
        else File.WriteAllText(Path.Combine(OptionDirectory(first), "resources", "one.json"), "Corrupted");

        var player = Player();
        var check = player.Inspect(first);
        Assert.Equal(issue, check.Issue);
        Assert.Equal(installed, check.CanRestore);
        Assert.Null(check.SwitchFrom);
        Assert.Equal(issue, Assert.Throws<PlayerInstallException>(() => player.Install(first)).Issue);
        if (installed) Assert.Equal(2, player.Restore());
        Assert.Equal(Original, File.ReadAllText(Path.Combine(game, "one.json")));
    }

    public void Dispose() => workspace.Dispose();
}
