using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Locara.Core;

public sealed record PlayerAssets(Stream Installer, Stream License, Stream Notices);
public sealed record PlayerBaseFile(string Path, string Hash);
public sealed record PlayerManifest(int Version, string Game, string Translator, string Engine, int Translations,
    PlayerBaseFile[] Required, PackageChange[] Changes)
{
    // Null means the language was not recorded by an earlier release.
    public string? TargetLocale { get; init; }
    public int OptionIndex { get; init; }
    public int OptionCount { get; init; } = 1;
}

public sealed class AmbiguousPlayerOptionsException() : IOException(
    "خياران للغة يُجريان التغييرات نفسها. اختر خيارًا واحدًا منهما. / Two language options make identical file changes. Include only one of them.");

internal sealed record PlayerPayload(string Stage, string Payload, PlayerManifest Manifest);

public sealed partial class ProjectService
{
    public PackagePreview PreviewPlayerLanguage(string locale, string? password = null, CancellationToken cancellation = default)
    {
        var (source, db) = CaptureBuildState(true, cancellation);
        using var index = Open(source, password, cancellation);
        var preview = Prepare(source, index, db with { TargetLanguageSlot = locale }, true, cancellation).Preview;
        if (preview.PlayerLocale == null || !string.Equals(preview.PlayerLocale, locale, StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Language unavailable for these files.");
        return preview;
    }

    public string CreatePlayerPackage(string folder, string game, string translator, PlayerAssets assets,
        PackagePreview reviewed, string? password = null, CancellationToken cancellation = default)
        => CreatePlayerPackage(folder, game, translator, assets, new[] { reviewed }, password, cancellation);

    public string CreatePlayerPackage(string folder, string game, string translator, PlayerAssets assets,
        IReadOnlyList<PackagePreview> plans, string? password = null, CancellationToken cancellation = default)
    {
        if (plans.Count is < 1 or > 64 || plans.Any(p => !p.Final || p.PlayerLocale == null)
            || plans.Select(p => p.PlayerLocale).Distinct(StringComparer.OrdinalIgnoreCase).Count() != plans.Count
            || !PlayerPackage.ValidLabel(game) || !PlayerPackage.ValidLabel(translator, optional: true))
            throw new InvalidDataException("Check the game and translator names.");
        string file = Path.Combine(Path.GetFullPath(folder), Identity.SafePath(game + "-Arabic.zip"));
        Identity.RequireNoLinks(file);
        var source = CurrentSource(cancellation);
        string root = PackageInstaller.ResolveInstallDestination(store);
        if (!Directory.Exists(folder) || Identity.Within(file, root) || File.Exists(file))
            throw new IOException("Choose a different export folder outside the game or change the game name.");
        string stage = Path.Combine(store.DirectoryPath, "outputs", "share-" + Guid.NewGuid().ToString("N"));
        Identity.RequireNoLinks(stage);
        Directory.CreateDirectory(stage);
        try
        {
            var payloads = new List<PlayerPayload>();
            foreach (var plan in plans)
            {
                cancellation.ThrowIfCancellationRequested();
                payloads.Add(BuildOption(Path.Combine(stage, payloads.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)), plan, payloads.Count));
            }
            PlayerPackage.WriteOptions(file, payloads, assets, cancellation);
            return file;
        }
        finally { Directory.Delete(stage, recursive: true); }

        PlayerPayload BuildOption(string stagePath, PackagePreview reviewed, int index)
        {
            var result = BuildSnapshot(stagePath, true, password, cancellation, reviewed, overlayOnly: true,
                playerLocale: reviewed.PlayerLocale);
            var install = JsonSerializer.Deserialize<InstallManifest>(File.ReadAllBytes(Path.Combine(stagePath, "install.json")))!;
            var changes = install.Changes.Where(x => x.OriginalHash != x.LocalizedHash).ToArray();
            List<PlayerBaseFile> required = [];
            // New overlays have no original at their target. Bind them to the actual input resources.
            if (!source.IsArchive && changes.Any(x => x.OriginalHash.Length == 0))
            {
                var replaced = changes.Select(c => c.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (string key in reviewed.Resources.Select(r => r.Path).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (replaced.Contains(key)) continue;
                    string path = PlayerPackage.Resolve(root, key);
                    string hash = PackageInstaller.FileHash(path, cancellation);
                    var scanned = store.Query("SELECT hash FROM files WHERE active=1 AND path=$path",
                        row => row.GetString(0), ("$path", key)).Single();
                    if (scanned != hash) throw new InvalidDataException("The source changed. Scan it again.");
                    required.Add(new(key, hash));
                }
            }
            var manifest = new PlayerManifest(1, game, translator, settings.ScannedEngine, result.Translations,
                required.ToArray(), changes)
            {
                TargetLocale = reviewed.PlayerLocale,
                OptionIndex = index,
                OptionCount = plans.Count
            };
            return new(stagePath, install.Payload, manifest);
        }
    }
}

public static class PlayerPackage
{
    private const int MetadataLimit = 16 * 1024 * 1024;
    private static readonly HashSet<string> ResourceTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ".json", ".csv", ".tsv", ".txt", ".xml", ".yaml", ".yml", ".ini", ".toml", ".xlsx", ".xlf", ".xliff",
        ".po", ".pot", ".mo", ".lang",
        ".translation", ".tres", ".res", ".pck", ".locres", ".uasset", ".uexp", ".pak",
        ".assets", ".resource", ".ress", ".bundle", ".ttf", ".otf", ".zip",
        ".strings", ".dlstrings", ".ilstrings", ".srt", ".vtt"
    };

    private static readonly HashSet<string> AllowedFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "data.win", "game.unx", "game.ios", "data.unity3d", "catalog.bin"
    };

    public static bool ValidLabel(string? text, bool optional = false) =>
        text is { Length: <= 96 } && (text.Length == 0 ? optional : text.Trim() == text && !text.EndsWith('.'))
        && !text.Any(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c)
            || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format);

    internal static string Resolve(string root, string relative)
    {
        if (Identity.SafePath(relative) != relative) throw new InvalidDataException("Unsafe path.");
        string full = Path.Combine(root, relative);
        Identity.RequireNoLinks(full);
        return full;
    }

    private static void Validate(PlayerManifest? manifest)
    {
        static bool Digest(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);
        if (manifest is not { Version: 1, Translations: > 0, Changes.Length: > 0, Required: not null }
            || manifest.OptionCount is < 1 or > 64 || manifest.OptionIndex < 0 || manifest.OptionIndex >= manifest.OptionCount
            || (manifest.TargetLocale != null && !ValidLabel(manifest.TargetLocale, true))
            || (manifest.OptionCount > 1 && manifest.TargetLocale == null)
            || !ValidLabel(manifest.Game) || !ValidLabel(manifest.Translator, true) || !ValidLabel(manifest.Engine))
            throw new InvalidDataException("Invalid package metadata.");
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool Allowed(string? path) => !string.IsNullOrEmpty(path) && Identity.SafePath(path) == path && paths.Add(path)
            && !path.Split('/').Any(s => s.StartsWith('.') || s.Contains('~') || s.Any(c => char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format))
            && (ResourceTypes.Contains(Path.GetExtension(path)) || AllowedFileNames.Contains(Path.GetFileName(path)))
            && !new[] { "manifest.json", "receipt.json", "install.json", "meta.json", "settings.json", "secrets.json" }
                .Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase);
        foreach (var item in manifest.Required)
            if (item == null || !Allowed(item.Path) || !Digest(item.Hash)) throw new InvalidDataException("Invalid base file.");
        bool hasBase = manifest.Required.Length != 0;
        foreach (var item in manifest.Changes)
        {
            if (item == null || !Allowed(item.Path) || !Digest(item.LocalizedHash) || item.OriginalHash == item.LocalizedHash
                || (item.OriginalHash != "" && !Digest(item.OriginalHash)))
                throw new NotSupportedException("Unsupported player resource. Use the traditional package builder.");
            hasBase |= item.OriginalHash.Length != 0;
        }
        if (!hasBase) throw new NotSupportedException("Missing base file fingerprint.");
    }

    internal static void Write(string file, string stage, string payload, PlayerManifest manifest,
        PlayerAssets assets, CancellationToken cancellation) =>
        WriteOptions(file, [new(stage, payload, manifest)], assets, cancellation);

    internal static string OptionPath(int index) => index == 0 ? "Translation" :
        "Translation/options/" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);

    internal static void WriteOptions(string file, IReadOnlyList<PlayerPayload> options, PlayerAssets assets,
        CancellationToken cancellation)
    {
        foreach (var option in options) Validate(option.Manifest);
        RequireDistinctChanges(options.Select(option => option.Manifest));
        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create))
            {
                void Add(string name, Stream input, string? expected = null)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (input.Length == 0 && expected == null) throw new InvalidDataException("Missing player assets.");
                    using var entry = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
                    using var hash = expected == null ? null : IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    Containers.Copy(input, entry, input.Length, cancellation, checksum: hash);
                    if (hash != null && Convert.ToHexString(hash.GetHashAndReset()) != expected)
                        throw new InvalidDataException("A staged resource changed.");
                }
                Add("Arabic-Setup.exe", assets.Installer);
                Add("Licenses/LICENSE", assets.License);
                Add("Licenses/THIRD-PARTY-LICENSES.txt", assets.Notices);
                foreach (string name in new[] { "Noto-Arabic-OFL.txt", "IBM-Plex-OFL.txt", "Amiri-OFL.txt" })
                {
                    string license = Resolve(options[0].Stage, name);
                    if (!File.Exists(license)) continue;
                    using var stream = File.OpenRead(license);
                    Add("Licenses/" + name, stream);
                }
                using (var instructions = new StreamWriter(zip.CreateEntry("تعليمات التثبيت.txt").Open(), Encoding.UTF8))
                {
                    instructions.WriteLine("فك الضغط بالكامل خارج مجلد اللعبة. أغلق اللعبة وشغّل Arabic-Setup.exe واختر مجلد اللعبة ثم اضغط تثبيت التعريب.");
                    instructions.WriteLine("اختر لغة الاستبدال من المثبّت ثم اختر اللغة نفسها داخل اللعبة لتظهر العربية. لا تخلط تعريبين على المجلد نفسه.");
                    instructions.WriteLine("للإزالة افتح المثبّت مجددًا واختر المجلد نفسه ثم اضغط إزالة التعريب واستعادة الأصل. احتفظ بنسخ الاستعادة المحلية.");
                    instructions.WriteLine("Extract everything outside the game folder. Close the game, run Arabic-Setup.exe, select the game folder and install.");
                    instructions.WriteLine("Select the same language in the game as in Setup. Do not mix installations.");
                    instructions.WriteLine("To restore, select the same folder and choose Remove. Keep the backups in %LOCALAPPDATA%\\LocaraPlayer\\PlayerInstalls.");
                }
                foreach (var (stage, payload, manifest) in options)
                {
                    var bytes = JsonSerializer.SerializeToUtf8Bytes(manifest);
                    if (bytes.Length > MetadataLimit) throw new InvalidDataException("Package metadata too large.");
                    string prefix = OptionPath(manifest.OptionIndex);
                    Add(prefix + "/share.json", new MemoryStream(bytes));
                    string resources = payload == "." ? stage : Resolve(stage, payload);
                    foreach (var item in manifest.Changes)
                    {
                        using var input = File.OpenRead(Resolve(resources, item.Path));
                        Add(prefix + "/resources/" + item.Path, input, item.LocalizedHash);
                    }
                }
            }
            cancellation.ThrowIfCancellationRequested();
            File.Move(temp, file);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    public static PlayerManifest Read(string folder) => ReadOptions(folder)[0];

    public static IReadOnlyList<PlayerManifest> ReadOptions(string folder)
    {
        var options = ReadValidatedOptions(folder);
        RequireDistinctChanges(options);
        return options;
    }

    internal static void RequireDistinctChanges(IEnumerable<PlayerManifest> options)
    {
        var previous = new List<PackageChange[]>();
        foreach (var option in options)
        {
            var ordered = option.Changes.OrderBy(change => change.Path, StringComparer.OrdinalIgnoreCase).ToArray();
            if (previous.Any(other => other.Length == ordered.Length && other.Zip(ordered).All(pair =>
                StringComparer.OrdinalIgnoreCase.Equals(pair.First.Path, pair.Second.Path)
                && StringComparer.OrdinalIgnoreCase.Equals(pair.First.OriginalHash, pair.Second.OriginalHash)
                && StringComparer.OrdinalIgnoreCase.Equals(pair.First.LocalizedHash, pair.Second.LocalizedHash))))
                throw new AmbiguousPlayerOptionsException();
            previous.Add(ordered);
        }
    }

    private static IReadOnlyList<PlayerManifest> ReadValidatedOptions(string folder)
    {
        var first = ReadOption(folder, 0);
        List<PlayerManifest> options = [first];
        for (int i = 1; i < first.OptionCount; i++)
        {
            var option = ReadOption(folder, i);
            if (option.Game != first.Game || option.Engine != first.Engine || option.Translator != first.Translator
                || option.OptionCount != first.OptionCount || options.Any(x => string.Equals(x.TargetLocale,
                    option.TargetLocale, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Invalid language options.");
            options.Add(option);
        }
        return options;
    }

    private static PlayerManifest ReadOption(string folder, int index)
    {
        using var input = File.OpenRead(Resolve(folder, OptionPath(index) + "/share.json"));
        if (input.Length > MetadataLimit) throw new InvalidDataException("Package metadata too large.");
        var manifest = JsonSerializer.Deserialize<PlayerManifest>(input);
        Validate(manifest);
        if (manifest!.OptionIndex != index) throw new InvalidDataException("Invalid language index.");
        return manifest;
    }
}
