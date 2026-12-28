using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class PlayerPackageTests
{
    private const string Original = """{"back":"Back","exit":"Exit"}""";
    private static PlayerAssets Assets() => new(new MemoryStream([1]), new MemoryStream([2]), new MemoryStream([3]));

    private static ProjectStore MakeProject(TempWorkspace ws)
    {
        string game = Directory.CreateDirectory(ws.PathOf("game")).FullName;
        File.WriteAllText(Path.Combine(game, "ui.json"), Original);
        File.WriteAllText(Path.Combine(game, "extra.txt"), "Unchanged material");
        var store = ProjectStore.Create(ws.PathOf("private"), "Private workspace", game, "generic");
        store.Set("secret", "private-value");
        new ProjectService(store).Scan();
        foreach (var unit in store.Units().Where(u => u.Path == "ui.json"))
        {
            unit.Target = unit.Source == "Back" ? "رجوع" : "مسودة";
            store.Save(unit, approve: unit.Source == "Back");
        }
        return store;
    }

    private static string Share(TempWorkspace ws, ProjectStore store)
    {
        var service = new ProjectService(store);
        var plan = service.Preview(true);
        string file = service.CreatePlayerPackage(ws.Root, "لعبة", "Team", Assets(), plan);
        Assert.Equal("لعبة-Arabic.zip", Path.GetFileName(file));
        ZipFile.ExtractToDirectory(file, ws.PathOf("التعريب"));
        return ws.PathOf("التعريب");
    }

    private static PlayerInstallation Player(TempWorkspace ws, long space = long.MaxValue) =>
        new(ws.PathOf("التعريب"), ws.PathOf("game"), ws.PathOf("cache"), _ => space);

    [Theory]
    [InlineData("recent.json")]
    [InlineData("workspace.txt")]
    [InlineData("Projects")]
    public void PlayerReceiptsAndUiFontCacheCannotHideEarlierProjects(string marker)
    {
        using var ws = new TempWorkspace();
        string primary = ws.PathOf("Locara");
        string legacy = ws.PathOf("Locara2");
        Assert.Equal(primary, LocaraPaths.ResolveStudioDirectory(ws.Root));
        Directory.CreateDirectory(legacy);
        if (marker == "Projects") Directory.CreateDirectory(Path.Combine(legacy, marker));
        else File.WriteAllText(Path.Combine(legacy, marker), "existing");
        Assert.Equal(legacy, LocaraPaths.ResolveStudioDirectory(ws.Root));
        Directory.CreateDirectory(Path.Combine(primary, "PlayerInstalls"));
        Directory.CreateDirectory(Path.Combine(primary, "ui-fonts"));
        Assert.Equal(legacy, LocaraPaths.ResolveStudioDirectory(ws.Root));
        File.WriteAllText(Path.Combine(primary, "recent.json"), "[]");
        Assert.Equal(primary, LocaraPaths.ResolveStudioDirectory(ws.Root));
        Assert.True(Path.Exists(Path.Combine(legacy, marker)));
    }

    [Fact]
    public void PlayerCanChooseAnIncludedLanguageWithoutChangingProjectSettings()
    {
        using var ws = new TempWorkspace();
        string game = ws.PathOf("game");
        string en = ws.PathOf("game", "locales", "en", "strings.json");
        string fr = ws.PathOf("game", "locales", "fr", "strings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(en)!);
        Directory.CreateDirectory(Path.GetDirectoryName(fr)!);
        File.WriteAllText(en, """{"greet":"Hello there, traveler!"}""");
        File.WriteAllText(fr, """{"greet":"Bonjour, voyageur !"}""");
        byte[] english = File.ReadAllBytes(en), french = File.ReadAllBytes(fr);
        using var store = ProjectStore.Create(ws.PathOf("project"), "Demo", game);
        var service = new ProjectService(store);
        service.Scan();
        var unit = Assert.Single(store.Units());
        unit.Target = "مرحبًا أيها المسافر!";
        store.Save(unit, true);
        var first = service.PreviewPlayerLanguage("");
        var second = service.PreviewPlayerLanguage("fr");
        Assert.Throws<NotSupportedException>(() => service.PreviewPlayerLanguage("xx"));
        string zip = service.CreatePlayerPackage(ws.Root, "Demo", "", Assets(), [first, second]);
        Assert.Equal("", new ProjectSettings(store).TargetLanguageSlot);
        string folder = ws.PathOf("التعريب");
        ZipFile.ExtractToDirectory(zip, folder);
        var options = PlayerPackage.ReadOptions(folder);
        Assert.Equal(2, options.Count);
        Assert.Equal("fr", options[1].TargetLocale);
        var player = Player(ws);
        Assert.Equal(PlayerIssue.Ready, player.Inspect(options[1]).Issue);
        Assert.False(Directory.Exists(ws.PathOf("cache")));
        Assert.Equal(1, player.Install(options[1]));
        Assert.Equal(english, File.ReadAllBytes(en));
        Assert.Equal(unit.Target, JsonDocument.Parse(File.ReadAllText(fr)).RootElement.GetProperty("greet").GetString());
        var installed = Player(ws).Inspect(options[1]);
        Assert.Equal(PlayerIssue.AlreadyInstalled, installed.Issue);
        Assert.Equal("fr", installed.InstalledLocale);
        Assert.True(installed.CanRestore);
        Assert.Equal(PlayerIssue.OtherInstalled, player.Inspect(options[0]).Issue);
        Assert.Equal("fr", player.Inspect(options[0]).InstalledLocale);
        Assert.Equal(1, player.Restore());
        Assert.Equal(french, File.ReadAllBytes(fr));
        Assert.Equal(PlayerIssue.Ready, player.Inspect(options[0]).Issue);
        Assert.Equal(1, player.Install(options[0]));
        Assert.Equal(french, File.ReadAllBytes(fr));
        Assert.Equal(1, player.Restore());
        Assert.Equal(english, File.ReadAllBytes(en));
    }

    [Fact]
    public void InspectionDistinguishesMissingChangedAndUnmanagedFilesWithoutWriting()
    {
        using var ws = new TempWorkspace();
        using var store = MakeProject(ws);
        string folder = Share(ws, store);
        var manifest = PlayerPackage.Read(folder);
        var player = Player(ws);
        string file = ws.PathOf("game", "ui.json");
        File.Delete(file);
        Assert.Equal(new PlayerCheck(PlayerIssue.MissingFile, "ui.json"), player.Inspect(manifest));
        File.WriteAllText(file, "other version");
        Assert.Equal(new PlayerCheck(PlayerIssue.WrongVersion, "ui.json"), player.Inspect(manifest));
        File.Copy(Path.Combine(folder, "Translation/resources/ui.json"), file, overwrite: true);
        Assert.Equal(PlayerIssue.Unmanaged, player.Inspect(manifest).Issue);
        Assert.False(player.Inspect(manifest).CanRestore);
        Assert.False(Directory.Exists(ws.PathOf("cache")));
        Assert.Equal(0, player.Restore());
        Assert.Equal(manifest.Changes[0].LocalizedHash, PackageInstaller.FileHash(file));
    }

    [Fact]
    public void LegacyPackagesDoNotGuessTheGameLanguageAndCanStillRestore()
    {
        using var ws = new TempWorkspace();
        using var store = MakeProject(ws);
        string folder = Share(ws, store);
        var m = PlayerPackage.Read(folder);
        File.WriteAllBytes(Path.Combine(folder, "Translation/share.json"), JsonSerializer.SerializeToUtf8Bytes(
            new { m.Version, m.Game, m.Translator, m.Engine, m.Translations, m.Required, m.Changes }));
        var old = Assert.Single(PlayerPackage.ReadOptions(folder));
        Assert.Null(old.TargetLocale);
        Assert.Equal(1, Player(ws).Install(old));
        Assert.True(Player(ws).Inspect(null).CanRestore);
        Assert.Equal(1, Player(ws).Restore());
    }

    [Fact]
    public void LanguageMetadataCannotChangeAfterSelection()
    {
        using var ws = new TempWorkspace();
        using var store = MakeProject(ws);
        string folder = Share(ws, store);
        var manifest = PlayerPackage.Read(folder);
        string path = Path.Combine(folder, "Translation/share.json");
        File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(manifest with { TargetLocale = "fr" }));
        Assert.Equal(PlayerIssue.DamagedPackage, Player(ws).Inspect(manifest).Issue);
        File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(manifest with { OptionCount = 9999 }));
        Assert.Throws<InvalidDataException>(() => PlayerPackage.ReadOptions(folder));
        Assert.Equal(Original, File.ReadAllText(ws.PathOf("game", "ui.json")));
    }

    [Fact]
    public void StandaloneStateIsSeparateAndExistingDestinationsRemainRestorable()
    {
        using var ws = new TempWorkspace();
        using var project = MakeProject(ws);
        var manifest = PlayerPackage.Read(Share(ws, project));
        string game = ws.PathOf("game");
        string legacy = Directory.CreateDirectory(ws.PathOf("Locara2")).FullName;
        File.WriteAllText(Path.Combine(legacy, "recent.json"), "[]");
        string newCache = PlayerInstallation.ResolvePlayerCache(ws.Root, game);
        var player = new PlayerInstallation(ws.PathOf("التعريب"), game, newCache, _ => long.MaxValue);
        Assert.Equal(1, player.Install(manifest));
        Assert.False(Directory.Exists(ws.PathOf("Locara")));
        Assert.Equal(legacy, LocaraPaths.ResolveStudioDirectory(ws.Root));
        Assert.Equal(1, player.Restore());

        string oldCache = ws.PathOf("Locara", "PlayerInstalls");
        var oldPlayer = new PlayerInstallation(ws.PathOf("التعريب"), game, oldCache, _ => long.MaxValue);
        Assert.Equal(1, oldPlayer.Install(manifest));
        string resolved = PlayerInstallation.ResolvePlayerCache(ws.Root, game + Path.DirectorySeparatorChar);
        Assert.Equal(oldCache, resolved);
        Assert.Equal(newCache, PlayerInstallation.ResolvePlayerCache(ws.Root, ws.PathOf("another")));
        Assert.Equal(legacy, LocaraPaths.ResolveStudioDirectory(ws.Root));
        Assert.Equal(1, new PlayerInstallation(ws.PathOf("التعريب"), game, resolved, _ => long.MaxValue).Restore());
        Assert.Equal(Original, File.ReadAllText(ws.PathOf("game", "ui.json")));
    }

    [Fact]
    public void ApprovedOnlyZipRestoresEvenWhenThePackageMoved()
    {
        using var ws = new TempWorkspace();
        using var store = MakeProject(ws);
        string folder = Share(ws, store);
        string[] entries = Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')).ToArray();
        Assert.Equal(new[] { "Arabic-Setup.exe", "Licenses/LICENSE", "Licenses/THIRD-PARTY-LICENSES.txt",
            "Translation/share.json", "Translation/resources/ui.json", "تعليمات التثبيت.txt" }.Order(), entries.Order());
        string data = string.Join("", entries.Select(f => File.ReadAllText(Path.Combine(folder, f))));
        foreach (string secret in new[] { "private-value", "Private workspace", "Unchanged material", ws.Root, "مسودة" })
            Assert.DoesNotContain(secret, data);
        var metadata = PlayerPackage.Read(folder);
        Assert.Equal(1, metadata.Translations);
        string ui = ws.PathOf("game", "ui.json");
        Assert.Equal(Original, File.ReadAllText(ui));
        Assert.Equal(1, Player(ws).Install(metadata));
        Assert.Equal("رجوع", JsonDocument.Parse(File.ReadAllText(ui)).RootElement.GetProperty("back").GetString());
        Assert.Equal("Exit", JsonDocument.Parse(File.ReadAllText(ui)).RootElement.GetProperty("exit").GetString());
        Assert.Equal(PlayerIssue.AlreadyInstalled, Assert.Throws<PlayerInstallException>(() => Player(ws).Install(metadata)).Issue);
        Directory.Move(folder, ws.PathOf("moved"));
        Assert.Equal(1, Player(ws).Restore());
        Assert.Equal(Identity.Hash(Encoding.UTF8.GetBytes(Original)), PackageInstaller.FileHash(ui));
        Assert.Equal(0, Player(ws).Restore());
    }

    [Fact]
    public void UnrealPlayerOptionsRouteArabicToTheSelectedLocres()
    {
        using var ws = new TempWorkspace();
        string paks = Directory.CreateDirectory(ws.PathOf("game", "Demo", "Content", "Paks")).FullName;
        string original = Path.Combine(paks, "Demo-Windows.pak");
        byte[] source = UnrealLocresFormat.Write(new UnrealLocresFormat.LocresDocument(3, [
            new UnrealLocresFormat.LocresNamespace(10u, "UI", [new UnrealLocresFormat.LocresEntry(100u, "Exit", 101u, "Exit")])
        ]));
        UnrealPakCodec.WritePatchPak(original, "../../../", [
            new UnrealPakPatchFile("Demo/Content/Localization/Game/en/Game.locres", source),
            new UnrealPakPatchFile("Demo/Content/Localization/Game/fr/Game.locres", source)
        ], targetVersion: 11);
        using var store = ProjectStore.Create(ws.PathOf("project"), "Synthetic", ws.PathOf("game"));
        var service = new ProjectService(store);
        service.Scan();
        var unit = Assert.Single(store.Units());
        unit.Target = "خروج";
        store.Save(unit, true);
        var plan = service.PreviewPlayerLanguage("fr");
        string zip = service.CreatePlayerPackage(ws.Root, "Demo", "", Assets(), [service.PreviewPlayerLanguage(""), plan]);
        string folder = ws.PathOf("التعريب");
        ZipFile.ExtractToDirectory(zip, folder);
        var french = PlayerPackage.ReadOptions(folder)[1];
        var player = Player(ws);
        player.Install(french);
        string overlay = ws.PathOf("game", Assert.Single(french.Changes).Path);
        var info = UnrealPakCodec.ReadIndex(overlay);
        var file = Assert.Single(info.Entries, x => x.Path.EndsWith(".locres", StringComparison.OrdinalIgnoreCase));
        Assert.EndsWith("/fr/Game.locres", file.Path, StringComparison.Ordinal);
        byte[] patched = UnrealPakCodec.ReadEntryBytes(overlay, file, info.Version, info.CompressionMethods);
        Assert.Contains("خروج", Encoding.Unicode.GetString(patched) + Encoding.Unicode.GetString(patched, 1, patched.Length - 1));
        Assert.Equal(1, player.Restore());
        File.WriteAllText(overlay, "foreign patch");
        Assert.Equal(PlayerIssue.ExistingPatch, player.Inspect(french).Issue);
        Assert.Equal("foreign patch", File.ReadAllText(overlay));
    }

    [Fact]
    public void NewUnrealPatchRequiresOriginalPakAndRemovesOnlyTheOverlay()
    {
        using var ws = new TempWorkspace();
        var paks = Directory.CreateDirectory(ws.PathOf("game", "Demo", "Content", "Paks"));
        byte[] text = UnrealLocresFormat.Write(new UnrealLocresFormat.LocresDocument(3, [
            new UnrealLocresFormat.LocresNamespace(10u, "UI", [new UnrealLocresFormat.LocresEntry(100u, "Exit", 101u, "Exit")])
        ]));
        string pak = Path.Combine(paks.FullName, "Demo-Windows.pak");
        UnrealPakCodec.WritePatchPak(pak, "../../../", [
            new UnrealPakPatchFile("Demo/Content/Localization/Game/en/Game.locres", text)
        ], targetVersion: 11);
        using var store = ProjectStore.Create(ws.PathOf("private"), "Synthetic", ws.PathOf("game"));
        new ProjectService(store).Scan();
        var unit = Assert.Single(store.Units());
        unit.Target = "خروج";
        store.Save(unit, true);
        var manifest = PlayerPackage.Read(Share(ws, store));
        var original = File.ReadAllBytes(pak);
        Assert.Equal(Identity.Hash(original), Assert.Single(manifest.Required).Hash);
        File.WriteAllBytes(pak, [0]);
        Assert.Equal(PlayerIssue.WrongVersion, Assert.Throws<PlayerInstallException>(() => Player(ws).Install(manifest)).Issue);
        File.WriteAllBytes(pak, original);
        Assert.Equal(1, Player(ws).Install(manifest));
        Assert.Equal(2, paks.GetFiles().Length);
        Assert.Equal(1, Player(ws).Restore());
        Assert.Single(paks.GetFiles());
        Assert.Equal(original, File.ReadAllBytes(pak));
    }

    [Fact]
    public void RunningGameBlocksBothOperations()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var ws = new TempWorkspace();
        using var store = MakeProject(ws);
        var manifest = PlayerPackage.Read(Share(ws, store));
        // The current test runner is a live executable inside this stand-in game directory.
        var player = new PlayerInstallation(ws.PathOf("التعريب"), Path.GetDirectoryName(Environment.ProcessPath!)!,
            ws.PathOf("cache"), _ => long.MaxValue);
        Assert.Equal(PlayerIssue.GameRunning, Assert.Throws<PlayerInstallException>(() => player.Install(manifest)).Issue);
        Assert.Equal(PlayerIssue.GameRunning, Assert.Throws<PlayerInstallException>(() => player.Restore()).Issue);
        Assert.False(Directory.Exists(ws.PathOf("cache")));
    }

    [Fact]
    public void ExportRefusesGameFolderAndCancellationLeavesNoPartialZip()
    {
        using var ws = new TempWorkspace();
        using var store = MakeProject(ws);
        var service = new ProjectService(store);
        var review = service.Preview(true);
        Assert.Throws<IOException>(() => service.CreatePlayerPackage(ws.PathOf("game"), "Test", "", Assets(), review));
        Assert.False(File.Exists(ws.PathOf("game", "Test-Arabic.zip")));
        string zip = ws.PathOf("cancelled.zip");
        var manifest = new PlayerManifest(1, "Game", "", "generic", 1, [],
            [new("ui.json", Identity.Hash([1]), Identity.Hash([2]))]);
        Assert.Throws<OperationCanceledException>(() =>
            PlayerPackage.Write(zip, ws.Root, ".", manifest, Assets(), new CancellationToken(true)));
        Assert.False(File.Exists(zip));
        Assert.Empty(Directory.GetFiles(ws.Root, "*.tmp"));
    }

    [Fact]
    public void ExchangeDoesNotOverwriteNewEditsSincePreview()
    {
        using var ws = new TempWorkspace();
        using var source = MakeProject(ws);
        string file = ws.PathOf("shared.locara-patch.json");
        LocaraPatchExchange.ExportApprovedPatch(source, file);
        using var target = ProjectStore.Create(ws.PathOf("target"), "Target", ws.PathOf("game"), "generic");
        new ProjectService(target).Scan();
        var preview = LocaraPatchExchange.PreviewImport(target, file);
        Assert.Equal(PatchMergeMode.FillEmptyOnly, preview.Mode);
        var unit = target.Units("Back").Single();
        unit.Target = "عودة";
        target.Save(unit, true);
        Assert.Throws<EditConflictException>(() => LocaraPatchExchange.ApplyImport(target, preview));
        Assert.Equal("عودة", target.Units("Back").Single().Target);
        Assert.Equal(Original, File.ReadAllText(ws.PathOf("game", "ui.json")));
    }

    [Theory]
    [InlineData("damage")]
    [InlineData("version")]
    [InlineData("space")]
    [InlineData("cancel")]
    [InlineData("review")]
    [InlineData("overlap")]
    public void RefusalLeavesTheGameUntouched(string scenario)
    {
        using var ws = new TempWorkspace();
        using var store = MakeProject(ws);
        string folder = Share(ws, store);
        var manifest = PlayerPackage.Read(folder);
        string ui = ws.PathOf("game", "ui.json");
        if (scenario == "damage") File.WriteAllText(Path.Combine(folder, "Translation/resources/ui.json"), "bad");
        if (scenario == "version") File.WriteAllText(ui, "other version");
        if (scenario == "review") manifest = manifest with { Game = "Changed" };
        if (scenario == "overlap")
            Assert.Throws<PlayerInstallException>(() => new PlayerInstallation(folder, ws.Root, ws.PathOf("cache"), _ => long.MaxValue));
        else if (scenario == "cancel")
            Assert.Throws<OperationCanceledException>(() => Player(ws).Install(manifest, new CancellationToken(true)));
        else
        {
            var issue = Assert.Throws<PlayerInstallException>(() => Player(ws, scenario == "space" ? 0 : long.MaxValue).Install(manifest)).Issue;
            Assert.Equal(scenario switch { "version" => PlayerIssue.WrongVersion, "space" => PlayerIssue.LowSpace, _ => PlayerIssue.DamagedPackage }, issue);
        }
        Assert.Equal(scenario == "version" ? "other version" : Original, File.ReadAllText(ui));
    }

    [Theory]
    [InlineData("../bad.json")]
    [InlineData("con.txt")]
    [InlineData("run.exe")]
    [InlineData("mods/a.dll")]
    [InlineData("receipt.json")]
    [InlineData("data.json:stream")]
    [InlineData("foo/../data.json")]
    [InlineData("C:/invalid.json")]
    [InlineData("UI.JSON")]
    [InlineData("scripts/dialog.lua")]
    [InlineData("game/script.rpy")]
    public void RejectsUnsafeOrDuplicateTargets(string path)
    {
        using var ws = new TempWorkspace();
        using var store = MakeProject(ws);
        string folder = Share(ws, store);
        var manifest = PlayerPackage.Read(folder);
        var bad = manifest with { Changes = [manifest.Changes[0], manifest.Changes[0] with { Path = path }] };
        File.WriteAllBytes(Path.Combine(folder, "Translation/share.json"), JsonSerializer.SerializeToUtf8Bytes(bad));
        var error = Record.Exception(() => PlayerPackage.Read(folder));
        Assert.True(error is InvalidDataException or NotSupportedException);
    }

    [Fact]
    public void RestoreAfterInterruptionProtectsExternalChanges()
    {
        using var ws = new TempWorkspace();
        using var store = MakeProject(ws);
        var manifest = PlayerPackage.Read(Share(ws, store));
        Player(ws).Install(manifest);
        string game = ws.PathOf("game");
        string ui = Path.Combine(game, "ui.json");
        string translated = File.ReadAllText(ui);
        string state = Assert.Single(Directory.GetDirectories(ws.PathOf("cache")));
        string id = Guid.NewGuid().ToString("N");
        Directory.Move(Path.Combine(state, "live-install"), Path.Combine(state, "live-install-next-" + id));
        string journal = Path.Combine(state, "live-install.pending.json");
        File.WriteAllText(journal, JsonSerializer.Serialize(new { Id = id, Destination = game, FoldPlugin = false, Phase = 1, HadLive = false }));
        File.WriteAllText(ui, "external");
        Assert.Throws<IOException>(() => Player(ws).Restore());
        Assert.True(File.Exists(journal));
        Assert.Equal("external", File.ReadAllText(ui));
        File.WriteAllText(ui, translated);
        Assert.Equal(1, Player(ws).Restore());
        Assert.Equal(Original, File.ReadAllText(ui));
        Assert.False(File.Exists(journal));
    }

    [Fact]
    public void LargeResourceStreamsAndAnExistingArchiveIsNeverOverwritten()
    {
        using var ws = new TempWorkspace();
        string stage = Directory.CreateDirectory(ws.PathOf("stage")).FullName;
        string file = Path.Combine(stage, "data.win");
        using (var stream = File.Create(file)) stream.SetLength(64L * 1024 * 1024);
        var change = new PackageChange("data.win", Identity.Hash([1]), PackageInstaller.FileHash(file));
        var manifest = new PlayerManifest(1, "Game", "", "gamemaker", 1, [], [change]);
        string zip = ws.PathOf("Game-Arabic.zip");
        PlayerPackage.Write(zip, stage, ".", manifest, Assets(), default);
        string digest = PackageInstaller.FileHash(zip);
        Assert.Throws<IOException>(() => PlayerPackage.Write(zip, stage, ".", manifest, Assets(), default));
        Assert.Equal(digest, PackageInstaller.FileHash(zip));
        Assert.Empty(Directory.GetFiles(ws.Root, "*.tmp"));
        using var archive = ZipFile.OpenRead(zip);
        Assert.Equal(new FileInfo(file).Length, archive.GetEntry("Translation/resources/data.win")!.Length);
    }

    [Theory]
    [InlineData("Strings/mod_english.dlstrings")]
    [InlineData("Strings/mod_english.ilstrings")]
    [InlineData("game.unx")]
    [InlineData("game.ios")]
    [InlineData("Demo_Data/data.unity3d")]
    [InlineData("Demo_Data/StreamingAssets/aa/catalog.bin")]
    [InlineData("lang/ui.ini")]
    [InlineData("lang/ui.toml")]
    [InlineData("lang/table.xlsx")]
    [InlineData("lang/strings.xlf")]
    [InlineData("lang/strings.xliff")]
    public void AcceptsSafeEngineAndOpenDataPlayerResources(string relativePath)
    {
        using var ws = new TempWorkspace();
        string stage = Directory.CreateDirectory(ws.PathOf("stage")).FullName;
        string full = Path.Combine(stage, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, [1, 2, 3, 4]);
        var change = new PackageChange(relativePath, Identity.Hash([9, 8]), PackageInstaller.FileHash(full));
        var manifest = new PlayerManifest(1, "SafeGame", "Locara", "generic", 1, [], [change]);
        string zip = ws.PathOf("SafeGame-Arabic.zip");
        PlayerPackage.Write(zip, stage, ".", manifest, Assets(), default);
        string extracted = ws.PathOf("extracted");
        ZipFile.ExtractToDirectory(zip, extracted);
        var loaded = PlayerPackage.Read(extracted);
        Assert.Equal(relativePath, Assert.Single(loaded.Changes).Path);
    }
}
