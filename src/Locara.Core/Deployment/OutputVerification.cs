using System.Security.Cryptography;
using System.Text.Json;

namespace Locara.Core;

public enum OutputCheck { Untested, Passed, Review, Failed }

public sealed class OutputVerification
{
    public OutputCheck Build { get; internal set; }
    public OutputCheck Paths { get; internal set; }
    public OutputCheck ReadBack { get; internal set; }
    public OutputCheck ApprovedIds { get; internal set; }
    public OutputCheck Encoding { get; internal set; }
    public OutputCheck Fonts { get; internal set; }
    public OutputCheck MixedDirection { get; internal set; }
    public OutputCheck Conflicts { get; internal set; }
    public OutputCheck Installation { get; internal set; }
    public OutputCheck Rollback { get; internal set; }
    public OutputCheck Restoration { get; internal set; }
    public OutputCheck Runtime => OutputCheck.Untested;
    public int Expected { get; internal set; }
    public int Approved { get; internal set; }
    public int Matched { get; internal set; }
    public int Mixed { get; internal set; }
    public int Files { get; internal set; }
    public bool? Final { get; internal set; }
    public bool Stale { get; internal set; }
    public string? ManifestSha256 { get; internal set; }
    public string? FirstMismatchId { get; internal set; }
}

public sealed partial class ProjectService
{
    private const string BuildEligibility = "target<>'' AND warning='' AND (status='approved' OR ($preview=1 AND status='translated'))";
    private sealed record OutputEvidence(int Version, bool Final, string Scan, string Units, int Expected, int Approved,
        string Install, int Written, bool Routed, bool Transformed, string? Settings = null);

    internal static string ComputeBuildSettingsDigest(
        string? targetLanguageSlot,
        string? gettextPoTarget,
        bool gameMakerShapeArabic,
        bool includeClassicUnityRtlPlugin,
        string? displayFontId,
        UnityArabicDisplayOptions unityDisplay,
        UnrealArabicDisplayOptions unrealDisplay,
        DisplayGroups groups) =>
        Identity.Hash(JsonSerializer.SerializeToUtf8Bytes(new
        {
            targetLanguageSlot = (targetLanguageSlot ?? "").Trim(),
            gettextPoTarget = (gettextPoTarget ?? "").Trim(),
            gameMakerShapeArabic,
            includeClassicUnityRtlPlugin,
            displayFontId = (displayFontId ?? "").Trim(),
            unityWrap = unityDisplay.WrapMode,
            unityFontScale = unityDisplay.FontScale.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
            unityShapeArabic = unityDisplay.ShapeArabic,
            unityContrastBoost = unityDisplay.ContrastBoost,
            unrealMode = unrealDisplay.Mode,
            unrealAnchorUiLeft = unrealDisplay.AnchorUiLeft,
            unrealAutoDetect = unrealDisplay.AutoDetect,
            unrealOverrides = unrealDisplay.Overrides?.Digest ?? "",
            displayGroups = groups.Digest ?? ""
        }));

    // Keep out source paths, row text and credentials. This is a consistency check, not a signature.
    private static OutputEvidence CreateOutputEvidence(BuildDbSnapshot db, BuildPlan plan, bool final, string staging,
        CancellationToken cancellation)
    {
        var rows = OutputDigest(db.Units.SelectMany(g => g), cancellation);
        string settingsDigest = ComputeBuildSettingsDigest(
            db.TargetLanguageSlot,
            db.GettextPoTarget,
            db.GameMakerShapeArabic,
            db.IncludeClassicUnityRtlPlugin,
            db.DisplayFont.Id,
            db.UnityDisplay,
            db.UnrealDisplay,
            db.Groups);
        return new(2, final, Identity.UnitId(db.ScannedSource, db.ScannedPackage + "\n" + db.ScanVersion),
            rows.Hash, rows.Expected, rows.Approved, PackageInstaller.FileHash(Path.Combine(staging, "install.json"), cancellation),
            plan.Preview.Resources.Sum(resource => resource.Translations),
            !string.IsNullOrEmpty(plan.Preview.PlayerLocale) || plan.Preview.SkippedUnroutableFiles.Count > 0,
            db.Groups.Text.Count > 0 || !db.UnrealDisplay.IsDefault || plan.ArabicDisplay,
            settingsDigest);
    }

    private static (string Hash, int Expected, int Approved) OutputDigest(IEnumerable<Unit> rows, CancellationToken cancellation)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        int expected = 0, approved = 0;
        foreach (var row in rows)
        {
            cancellation.ThrowIfCancellationRequested();
            expected++;
            if (row.Status == "approved") approved++;
            hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(new { row.Id, row.Path, row.Locator, row.Target, row.Status, row.Revision }));
        }
        return (Convert.ToHexString(hash.GetHashAndReset()), expected, approved);
    }

    private static bool IsDocumentHash(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

    private static string CheckedFile(string root, string path)
    {
        if (Identity.SafePath(path) != path.Replace('\\', '/')) throw new InvalidDataException();
        string file = Path.GetFullPath(Path.Combine(root, path));
        if (!Identity.Within(file, root)) throw new InvalidDataException();
        Identity.RequireNoLinks(file);
        return file;
    }

    private static byte[] ReadMetadata(string directory, string name)
    {
        using var file = File.OpenRead(CheckedFile(directory, name));
        if (file.Length > 64 * 1024 * 1024) throw new InvalidDataException();
        var bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }

    public bool HasCurrentFinalOutput(string? directory = null, string? password = null, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        string target = directory ?? store.LastOutput;
        if (string.IsNullOrWhiteSpace(target)) return false;
        var result = VerifyOutput(target, password, cancellation);
        return result is
        {
            Final: true,
            Stale: false,
            Build: OutputCheck.Passed,
            Paths: OutputCheck.Passed,
            ReadBack: OutputCheck.Passed,
            ApprovedIds: not OutputCheck.Failed,
            Encoding: not OutputCheck.Failed,
            Expected: > 0
        };
    }

    public OutputVerification VerifyOutput(string directory, string? password = null, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        var result = new OutputVerification();
        try
        {
            if (!Path.IsPathFullyQualified(directory) || directory.Replace('/', '\\').StartsWith(@"\\", StringComparison.Ordinal))
                throw new InvalidDataException();
            var metadata = ReadMetadata(directory, "manifest.json");
            result.ManifestSha256 = Convert.ToHexString(SHA256.HashData(metadata));
            using var document = JsonDocument.Parse(metadata,
                new JsonDocumentOptions { AllowDuplicateProperties = false });
            var manifest = document.RootElement;
            if (!manifest.TryGetProperty("verification", out var element) || element.ValueKind == JsonValueKind.Null)
                return result; // Legacy and diagnostic builds lack a comparable snapshot.
            var evidence = element.Deserialize<OutputEvidence>() ?? throw new InvalidDataException();
            if (evidence.Version is not (1 or 2)) return result;
            var raw = ReadMetadata(directory, "install.json");
            if (evidence.Install != Identity.Hash(raw) || manifest.GetProperty("mode").GetString() != (evidence.Final ? "final" : "preview")
                || evidence.Written < 0 || manifest.GetProperty("translations").GetInt32() != evidence.Written
                || !IsDocumentHash(evidence.Scan) || !IsDocumentHash(evidence.Units)
                || (evidence.Version == 2 && !IsDocumentHash(evidence.Settings))
                || evidence.Expected < 0 || evidence.Approved < 0 || evidence.Approved > evidence.Expected
                || (evidence.Final && evidence.Expected != evidence.Approved))
                throw new InvalidDataException();
            var install = JsonSerializer.Deserialize<InstallManifest>(raw) ?? throw new InvalidDataException();
            var container = manifest.GetProperty("container").GetString() ?? throw new InvalidDataException();
            var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in manifest.GetProperty("files").EnumerateArray())
            {
                cancellation.ThrowIfCancellationRequested();
                string path = file.GetProperty("path").GetString() ?? throw new InvalidDataException();
                string hash = file.GetProperty("hash").GetString() ?? throw new InvalidDataException();
                if (!IsDocumentHash(hash) || Identity.SafePath(path) != path || !hashes.TryAdd(path, hash)) throw new InvalidDataException();
            }
            if (install.Changes == null || install.Payload is not ("resources" or "archive" or ".")
                || (container.Length == 0) != (install.Payload == "resources"))
                throw new InvalidDataException();
            string payload = install.Payload == "." ? directory : CheckedFile(directory, install.Payload);
            string target = container.Length == 0 ? payload : CheckedFile(payload, container);
            var changes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var change in install.Changes)
            {
                if (change == null || string.IsNullOrEmpty(change.Path) || !changes.Add(Identity.SafePath(change.Path))
                    || (change.OriginalHash != "" && !IsDocumentHash(change.OriginalHash))
                    || !IsDocumentHash(change.LocalizedHash)) throw new InvalidDataException();
                CheckedFile(payload, change.Path);
                if (container.Length == 0 && hashes.GetValueOrDefault(change.Path) != change.LocalizedHash)
                    throw new InvalidDataException();
            }
            if (container.Length != 0 && !Containers.IsArchive(target)) throw new InvalidDataException();
            result.Paths = result.Build = OutputCheck.Passed;
            result.Final = evidence.Final;
            result.Expected = evidence.Expected;
            result.Approved = evidence.Approved;
            result.ReadBack = OutputCheck.Failed;
            IContainerAdapter adapter = container.Length == 0 ? new FolderContainer() : Containers.For(target);
            using var index = adapter.Index(target, password, cancellation);
            var files = new Dictionary<string, ResourceEntry>(StringComparer.Ordinal);
            foreach (var entry in index.Entries)
            {
                cancellation.ThrowIfCancellationRequested();
                if (!hashes.Remove(entry.Path, out string? hash) || entry.Hash(cancellation) != hash) return result;
                files.Add(entry.Path, entry);
                result.Files++;
                InspectOutputFont(entry, result, cancellation);
            }
            foreach (var change in install.Changes)
            {
                if (container.Length == 0) continue; // Already checked against both manifests.
                if (change.Path != container && (!hashes.Remove(change.Path, out string? hash) || hash != change.LocalizedHash))
                    return result;
                if (PackageInstaller.FileHash(CheckedFile(payload, change.Path), cancellation) != change.LocalizedHash)
                    return result;
            }
            if (hashes.Count != 0) return result;
            result.ReadBack = OutputCheck.Passed;
            string? currentSettingsDigest = evidence.Version == 2
                ? ComputeBuildSettingsDigest(
                    settings.TargetLanguageSlot,
                    settings.GettextPoTarget,
                    settings.GameMakerShapeArabic,
                    settings.IncludeClassicUnityRtlPlugin,
                    settings.ResolveDisplayFont().Id,
                    settings.ResolveUnityDisplayOptions(),
                    settings.ResolveUnrealDisplayOptions(),
                    DisplayGroups.Read(store))
                : null;
            result.Stale = settings.Source != settings.ScannedSource
                || evidence.Scan != Identity.UnitId(settings.ScannedSource, settings.ScannedPackage + "\n" + settings.ScanVersion)
                || (evidence.Version == 2 && !string.Equals(evidence.Settings, currentSettingsDigest, StringComparison.OrdinalIgnoreCase));
            if (!result.Stale)
            {
                var rows = store.Query($"""
                    SELECT id,path,locator,source,target,context,status,warning,revision,imported FROM units
                    WHERE active=1 AND {BuildEligibility} ORDER BY path,locator
                    """, ProjectStore.ReadUnit, ("$preview", !evidence.Final));
                result.Stale = OutputDigest(rows, cancellation) != (evidence.Units, evidence.Expected, evidence.Approved);
                if (!result.Stale)
                {
                    InspectOutputRows(rows, files, evidence, result, cancellation);
                    InspectOutputDeployment(install, result, cancellation);
                }
            }
            if (result.Stale || (evidence.Written != evidence.Expected && result.ApprovedIds == OutputCheck.Passed))
                result.ApprovedIds = OutputCheck.Review;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            // Do not surface exception text containing private paths, archive names or user input.
            if (result.Build == OutputCheck.Untested) result.Paths = result.Build = OutputCheck.Failed;
            else if (result.ReadBack == OutputCheck.Passed) result.Conflicts = OutputCheck.Review;
        }
        return result;
    }
}
