using System.Text;
using System.Text.Json;

namespace Locara.Core;

public enum PlayerIssue
{
    Ready, UnsafeFolder, GameRunning, WrongVersion, DamagedPackage, LowSpace, AlreadyInstalled,
    NeedsRestore, MissingFile, ExistingPatch, Unmanaged, OtherInstalled, ChangedExternally, MissingPackage, AmbiguousOptions
}

public sealed record PlayerCheck(PlayerIssue Issue, string Resource = "", bool CanRestore = false, string? InstalledLocale = null)
{
    public PlayerManifest? SwitchFrom { get; init; }
}

public sealed class PlayerInstallException(PlayerIssue issue) : IOException(issue.ToString())
{
    public PlayerIssue Issue { get; } = issue;
}

/// <summary>Local per-destination state is independent of the extracted distribution and the studio.</summary>
public sealed class PlayerInstallation
{
    private readonly string folder;
    private readonly string game;
    private readonly string state;
    private readonly Func<string, long> freeBytes;

    public PlayerInstallation(string folder, string game) : this(folder, game,
        ResolvePlayerCache(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), game),
        root => new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace) { }

    private static string DestinationId(string path) =>
        Identity.Hash(Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)).ToUpperInvariant()));

    internal static string ResolvePlayerCache(string localAppData, string game)
    {
        // Keep existing receipts reachable by destination, independently of Studio profile selection.
        string previous = Path.Combine(localAppData, "Locara", "PlayerInstalls");
        string current = Path.Combine(localAppData, "LocaraPlayer", "PlayerInstalls");
        if (!Path.IsPathFullyQualified(game)) return current;
        string key = DestinationId(game);
        return Directory.Exists(Path.Combine(previous, key)) ? previous : current;
    }

    internal PlayerInstallation(string folder, string game, string cache, Func<string, long> freeBytes)
    {
        static string Canonical(string path)
        {
            if (!Path.IsPathFullyQualified(path))
                throw new PlayerInstallException(PlayerIssue.UnsafeFolder);
            string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (full.StartsWith(@"\\", StringComparison.Ordinal) || full == Path.GetPathRoot(full))
                throw new PlayerInstallException(PlayerIssue.UnsafeFolder);
            Identity.RequireNoLinks(full);
            return full;
        }
        static bool Overlap(string a, string b) => Identity.Within(a, b) || Identity.Within(b, a);
        this.folder = Canonical(folder);
        this.game = Canonical(game);
        cache = Canonical(cache);
        if (!Directory.Exists(this.game) || Overlap(this.folder, this.game)
            || Overlap(this.game, cache) || Overlap(this.folder, cache))
            throw new PlayerInstallException(PlayerIssue.UnsafeFolder);
        state = PlayerPackage.Resolve(cache, DestinationId(this.game));
        this.freeBytes = freeBytes;
    }

    private void CheckClosed()
    {
        if (PackageInstaller.FindRunningExecutableIn(game) != null)
            throw new PlayerInstallException(PlayerIssue.GameRunning);
    }

    private ProjectStore OpenState()
    {
        var store = File.Exists(PlayerPackage.Resolve(state, "project.db"))
            ? new ProjectStore(state)
            : ProjectStore.Create(state, "Player", game);
        if (string.Equals(store.Info.Source, game, StringComparison.OrdinalIgnoreCase)) return store;
        store.Dispose();
        throw new PlayerInstallException(PlayerIssue.UnsafeFolder);
    }

    public int Restore(CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        CheckClosed();
        if (!File.Exists(PlayerPackage.Resolve(state, "project.db"))) return 0;
        using var store = OpenState();
        return PackageInstaller.RestoreConfirmedDestination(store, game, cancellation);
    }

    public PlayerCheck Inspect(PlayerManifest? reviewed, CancellationToken cancellation = default) =>
        Check(reviewed, cancellation, out _, out _);

    private PlayerCheck Check(PlayerManifest? reviewed, CancellationToken cancellation, out PlayerManifest? manifest, out string? binding)
    {
        cancellation.ThrowIfCancellationRequested();
        manifest = null;
        binding = null;
        if (PackageInstaller.FindRunningExecutableIn(game) != null) return new(PlayerIssue.GameRunning);
        if (File.Exists(PlayerPackage.Resolve(state, "project.db")))
        {
            using var store = ProjectStore.OpenReadOnly(state);
            if (!string.Equals(store.Info.Source, game, StringComparison.OrdinalIgnoreCase))
                return new(PlayerIssue.UnsafeFolder);
            var inspection = PackageInstaller.InspectInPlaceStatus(store, cancellation);
            switch (inspection.Health)
            {
                case InPlaceInstallHealth.Installed:
                    var receipt = JsonSerializer.Deserialize<InstallReceipt>(File.ReadAllBytes(
                        PlayerPackage.Resolve(inspection.ReceiptDirectory, "receipt.json")))!;
                    foreach (var item in receipt.Changes)
                    {
                        string installed = PlayerPackage.Resolve(game, item.Path);
                        if (!File.Exists(installed) || PackageInstaller.FileHash(installed, cancellation) != item.LocalizedHash)
                            return new(PlayerIssue.NeedsRestore, item.Path, true);
                    }
                    var packageError = ReadPackage(out var options);
                    if (packageError != null) return packageError with { CanRestore = true };
                    if (reviewed == null) return new(PlayerIssue.OtherInstalled, CanRestore: true);
                    manifest = MatchReviewed(reviewed, options);
                    if (manifest == null) return new(PlayerIssue.DamagedPackage, CanRestore: true);
                    binding = PackageBinding(options);
                    var installedOptions = options.Where(option => receipt.Changes.SequenceEqual(option.Changes)).ToArray();
                    var installedOption = installedOptions.Length == 1 ? installedOptions[0] : null;
                    var installedState = inspection.State;
                    bool recognized = installedState?.Engine == manifest.Engine && installedState.Summary == manifest.Game
                        && (installedState.PlayerPackageId == null || installedState.PlayerPackageId == binding)
                        && (installedState.InstalledLocale == null || installedState.InstalledLocale == installedOption?.TargetLocale);
                    if (!recognized || installedOption == null)
                        return new(PlayerIssue.OtherInstalled, CanRestore: true);
                    if (installedOption.OptionIndex == manifest.OptionIndex)
                    {
                        var mismatch = CheckBase(manifest, cancellation, path => PlayerPackage.Resolve(game, path));
                        mismatch ??= CheckPayload(manifest, cancellation, out _);
                        return mismatch == null ? new(PlayerIssue.AlreadyInstalled, CanRestore: true, InstalledLocale: manifest.TargetLocale)
                            : mismatch with { CanRestore = true };
                    }

                    var previous = receipt.Changes.ToDictionary(change => change.Path, StringComparer.OrdinalIgnoreCase);
                    string? RestoredFile(string path)
                    {
                        if (!previous.TryGetValue(path, out var item)) return PlayerPackage.Resolve(game, path);
                        return item.OriginalHash.Length == 0 ? null
                            : PlayerPackage.Resolve(inspection.ReceiptDirectory, "original/" + item.Path);
                    }

                    var projected = CheckClean(manifest, cancellation, RestoredFile);
                    return projected.Issue == PlayerIssue.Ready
                        ? new(PlayerIssue.OtherInstalled, CanRestore: true, InstalledLocale: installedOption.TargetLocale) { SwitchFrom = installedOption }
                        : projected with { CanRestore = true, InstalledLocale = installedOption.TargetLocale };
                case InPlaceInstallHealth.RecoveryRequired:
                    return new(PlayerIssue.NeedsRestore, CanRestore: inspection.RestoreDestination != null);
                case InPlaceInstallHealth.ModifiedExternally:
                    return new(PlayerIssue.ChangedExternally);
                case InPlaceInstallHealth.DifferentDestination:
                    return new(PlayerIssue.UnsafeFolder);
            }
        }
        var readError = ReadPackage(out var available);
        if (readError != null) return readError;
        if (reviewed == null) return new(PlayerIssue.DamagedPackage);
        manifest = MatchReviewed(reviewed, available);
        if (manifest == null) return new(PlayerIssue.DamagedPackage);
        binding = PackageBinding(available);
        return CheckClean(manifest, cancellation, path => PlayerPackage.Resolve(game, path));
    }

    private PlayerCheck? ReadPackage(out IReadOnlyList<PlayerManifest> options)
    {
        try
        {
            options = PlayerPackage.ReadOptions(folder);
            return null;
        }
        catch (Exception error) when (PackageReadIssue(error) != null)
        {
            options = [];
            return new(PackageReadIssue(error)!.Value);
        }
    }

    public static PlayerIssue? PackageReadIssue(Exception error) => error switch
    {
        AmbiguousPlayerOptionsException => PlayerIssue.AmbiguousOptions,
        DirectoryNotFoundException or FileNotFoundException => PlayerIssue.MissingPackage,
        IOException or InvalidDataException or UnauthorizedAccessException or JsonException or NotSupportedException
            => PlayerIssue.DamagedPackage,
        _ => null
    };

    private PlayerCheck? CheckPayload(PlayerManifest manifest, CancellationToken cancellation, out long localized)
    {
        localized = 0;
        string resource = "";
        try
        {
            string package = PlayerPackage.Resolve(folder, PlayerPackage.OptionPath(manifest.OptionIndex));
            foreach (var item in manifest.Changes)
            {
                cancellation.ThrowIfCancellationRequested();
                resource = item.Path;
                string input = PlayerPackage.Resolve(package, "resources/" + item.Path);
                if (PackageInstaller.FileHash(input, cancellation) != item.LocalizedHash)
                    return new(PlayerIssue.DamagedPackage, resource);
                localized = checked(localized + new FileInfo(input).Length);
            }
            return null;
        }
        catch (Exception error) when (PackageReadIssue(error) != null)
        {
            return new(PackageReadIssue(error)!.Value, resource);
        }
    }

    private static PlayerManifest? MatchReviewed(PlayerManifest reviewed, IReadOnlyList<PlayerManifest> options) =>
        (uint)reviewed.OptionIndex < (uint)options.Count && SameOption(options[reviewed.OptionIndex], reviewed)
            ? options[reviewed.OptionIndex] : null;

    private static bool SameOption(PlayerManifest first, PlayerManifest second) =>
        first.Version == second.Version && first.Game == second.Game && first.Engine == second.Engine
        && first.Translator == second.Translator && first.TargetLocale == second.TargetLocale
        && first.OptionCount == second.OptionCount && first.OptionIndex == second.OptionIndex
        && first.Translations == second.Translations && first.Required.SequenceEqual(second.Required)
        && first.Changes.SequenceEqual(second.Changes);

    private static string PackageBinding(IReadOnlyList<PlayerManifest> options) =>
        Identity.Hash(JsonSerializer.SerializeToUtf8Bytes(options));

    private PlayerCheck CheckClean(PlayerManifest manifest, CancellationToken cancellation, Func<string, string?> currentFile)
    {
        var error = CheckPayload(manifest, cancellation, out long localized) ?? CheckBase(manifest, cancellation, currentFile);
        if (error != null) return error;
        long originals = 0;
        int matching = 0;
        foreach (var item in manifest.Changes)
        {
            cancellation.ThrowIfCancellationRequested();
            string? target = currentFile(item.Path);
            if (Directory.Exists(target)) return new(PlayerIssue.ExistingPatch, item.Path);
            if (!File.Exists(target))
            {
                if (item.OriginalHash.Length != 0) return new(PlayerIssue.MissingFile, item.Path);
            }
            else
            {
                string hash = PackageInstaller.FileHash(target, cancellation);
                if (hash == item.LocalizedHash) matching++;
                else if (item.OriginalHash.Length == 0) return new(PlayerIssue.ExistingPatch, item.Path);
                else if (hash != item.OriginalHash) return new(PlayerIssue.WrongVersion, item.Path);
            }
            if (item.OriginalHash.Length != 0) originals = checked(originals + new FileInfo(target!).Length);
        }
        if (matching > 0) return matching == manifest.Changes.Length
            ? new(PlayerIssue.Unmanaged, InstalledLocale: manifest.TargetLocale) : new(PlayerIssue.ExistingPatch);
        const long margin = 4 * 1024 * 1024;
        bool sharedDrive = string.Equals(Path.GetPathRoot(game), Path.GetPathRoot(state), StringComparison.OrdinalIgnoreCase);
        if (freeBytes(game) < checked(localized + margin + (sharedDrive ? originals : 0)) || freeBytes(state) < originals + margin)
            return new(PlayerIssue.LowSpace);
        return new(PlayerIssue.Ready);
    }

    private PlayerCheck? CheckBase(PlayerManifest manifest, CancellationToken cancellation, Func<string, string?> currentFile)
    {
        foreach (var item in manifest.Required)
        {
            string? path = currentFile(item.Path);
            if (!File.Exists(path)) return new(PlayerIssue.MissingFile, item.Path);
            if (PackageInstaller.FileHash(path, cancellation) != item.Hash)
                return new(PlayerIssue.WrongVersion, item.Path);
        }
        return null;
    }

    public int Install(PlayerManifest reviewed, CancellationToken cancellation = default)
    {
        var check = Check(reviewed, cancellation, out var validated, out var binding);
        if (check.Issue != PlayerIssue.Ready) throw new PlayerInstallException(check.Issue);
        var manifest = validated!;
        string package = PlayerPackage.Resolve(folder, PlayerPackage.OptionPath(manifest.OptionIndex));
        using var store = OpenState();
        return PackageInstaller.InstallChecked(store, package, manifest.Engine, manifest.Game, cancellation,
            replaceExistingLocaraPatches: false, new InstallManifest("resources", manifest.Changes),
            installedLocale: manifest.TargetLocale, playerPackageId: binding).Files;
    }

    public int Switch(PlayerManifest reviewed, PlayerManifest confirmedInstalled, CancellationToken cancellation = default)
    {
        var check = Check(reviewed, cancellation, out var validated, out var binding);
        if (check.SwitchFrom is not { } current || !SameOption(current, confirmedInstalled))
            throw new PlayerInstallException(check.Issue == PlayerIssue.Ready ? PlayerIssue.OtherInstalled : check.Issue);
        var manifest = validated!;
        string package = PlayerPackage.Resolve(folder, PlayerPackage.OptionPath(manifest.OptionIndex));
        using var store = OpenState();
        return PackageInstaller.InstallChecked(store, package, manifest.Engine, manifest.Game, cancellation,
            replaceExistingLocaraPatches: false, new InstallManifest("resources", manifest.Changes),
            expectedInstalled: current.Changes, afterRestore: () =>
            {
                CheckClosed();
                var packageError = ReadPackage(out var options);
                if (packageError != null) throw new PlayerInstallException(packageError.Issue);
                if (PackageBinding(options) != binding)
                    throw new PlayerInstallException(PlayerIssue.DamagedPackage);
                var clean = CheckClean(manifest, cancellation, path => PlayerPackage.Resolve(game, path));
                if (clean.Issue != PlayerIssue.Ready) throw new PlayerInstallException(clean.Issue);
            }, installedLocale: manifest.TargetLocale, playerPackageId: binding).Files;
    }
}
