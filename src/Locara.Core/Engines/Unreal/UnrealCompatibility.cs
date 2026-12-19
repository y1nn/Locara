using System.Security.Cryptography;
using System.Text;

namespace Locara.Core;

public sealed record UnrealBinary(string RelativePath, string Sha256, string[] Signals);
public sealed record UnrealReport(string Root, UnrealBinary[] Files, string[] Alternatives, bool Changed, bool Incomplete)
{
    public string[] Signals => Files.SelectMany(f => f.Signals).Distinct().ToArray();
    public string Fingerprint => Files.Length == 0 ? "" : Identity.Hash(
        System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(Files.Select(f => new { f.RelativePath, f.Sha256 })));
}

/// <summary>Read-only evidence. A string in a binary does not prove a rendering defect.</summary>
public static class UnrealCompatibility
{
    internal static readonly string[] Markers = ["ProtoAnimatedText", "Proto Animated Text", "ProtoRichTextBlock", "LBLPrint"];
    private static readonly (string Name, byte[] Bytes)[] Patterns = Markers.Concat(["AnimatedText", "Animated Text", "TypewriterText"])
        .SelectMany(m => new[] { (m, Encoding.ASCII.GetBytes(m)), (m, Encoding.Unicode.GetBytes(m)) }).ToArray();
    private const long MaximumExecutableBytes = 1024L * 1024 * 1024;
    private const int MaximumExecutables = 12;
    private const int MaximumFolders = 256;
    private const int Chunk = 256 * 1024;
    private static readonly int Overlap = Patterns.Max(p => p.Bytes.Length) - 1;

    internal static UnrealBinary InspectFile(string file, string relative, CancellationToken token)
    {
        Identity.RequireNoLinks(file);
        using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan);
        if (input.Length > MaximumExecutableBytes)
            throw new InvalidDataException("Executable exceeds the compatibility scan limit.");
        long totalRead = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[Chunk + Overlap];
        var found = new HashSet<string>();
        int keep = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            int read = input.Read(buffer, keep, Chunk);
            if (read == 0) break;
            totalRead += read;
            if (totalRead > MaximumExecutableBytes)
                throw new InvalidDataException("Executable exceeds the compatibility scan limit.");
            hash.AppendData(buffer, keep, read);
            var window = buffer.AsSpan(0, keep + read);
            foreach (var (name, pattern) in Patterns)
                if (!found.Contains(name) && window.IndexOf(pattern) >= 0) found.Add(name);
            keep = Math.Min(Overlap, window.Length);
            window[^keep..].CopyTo(buffer);
        }
        return new(relative, Convert.ToHexString(hash.GetHashAndReset()), found.Order(StringComparer.Ordinal).ToArray());
    }

    private static string Key(ProjectStore store) => "ue-compat-v1:" + new ProjectSettings(store).SourceScope;

    public static UnrealReport? Read(ProjectStore store, CancellationToken token, bool checkLibraries = true,
        IReadOnlyList<string>? otherRoots = null)
    {
        token.ThrowIfCancellationRequested();
        string? root = GetRoot(store);
        if (root == null) return null;
        var report = Scan(root, store.Get(Key(store)), token);
        if (report.Files.Length == 0) return report;

        var roots = otherRoots ?? [];
        bool incomplete = report.Incomplete;
        if (checkLibraries)
        {
            try { roots = roots.Concat(SteamLibrary.Discover(token).Select(game => game.Directory)).ToArray(); }
            catch (Exception e) when (IsScanError(e)) { incomplete = true; }
        }

        long remainingAlternateBytes = MaximumExecutableBytes;
        var alternatives = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { root };
        foreach (string source in roots.Take(MaximumFolders))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (!Path.IsPathFullyQualified(source)) continue;
                string candidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
                if (!visited.Add(candidate) || candidate == Path.GetPathRoot(candidate) || !Directory.Exists(candidate))
                    continue;
                Identity.RequireNoLinks(candidate);
                bool sameFolderName = Path.GetFileName(candidate).Equals(Path.GetFileName(root), StringComparison.OrdinalIgnoreCase);
                foreach (var binary in report.Files)
                {
                    string path = Path.Combine(candidate, binary.RelativePath);
                    Identity.RequireNoLinks(path);
                    if (!File.Exists(path)) continue;
                    // Identical folder names and layout also surface copies on different game versions.
                    if (!sameFolderName)
                    {
                        long length = new FileInfo(path).Length;
                        if (length != new FileInfo(Path.Combine(root, binary.RelativePath)).Length) continue;
                        if (length > remainingAlternateBytes)
                        {
                            incomplete = true;
                            continue;
                        }
                        remainingAlternateBytes -= length;
                        if (InspectFile(path, binary.RelativePath, token).Sha256 != binary.Sha256) continue;
                    }
                    alternatives.Add(candidate);
                    break;
                }
            }
            catch (Exception e) when (IsScanError(e) || e is ArgumentException or NotSupportedException)
            {
                incomplete = true;
            }
        }
        return report with
        {
            Alternatives = alternatives.Order(StringComparer.OrdinalIgnoreCase).ToArray(),
            Incomplete = incomplete || roots.Count > MaximumFolders
        };
    }

    private static string? GetRoot(ProjectStore store)
    {
        var settings = new ProjectSettings(store);
        if (settings.ScannedEngine.Length == 0 || settings.Source != settings.ScannedSource
            || !Path.IsPathFullyQualified(settings.Source)) return null;
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(settings.Source));
        return root != Path.GetPathRoot(root) && Directory.Exists(root) ? root : null;
    }

    public static void RecordInitial(ProjectStore store, UnrealReport report)
    {
        if (report.Incomplete || report.Changed || report.Files.Length == 0 ||
            !string.Equals(report.Root, GetRoot(store), StringComparison.OrdinalIgnoreCase)) return;
        store.Execute("INSERT OR IGNORE INTO settings(key,value) VALUES($key,$hash)",
            ("$key", Key(store)), ("$hash", report.Fingerprint));
    }

    public static void Remember(ProjectStore store, UnrealReport report)
    {
        if (report.Incomplete || report.Files.Length == 0 || !string.Equals(
            report.Root, GetRoot(store), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("تعذّر حفظ بصمة غير مكتملة أو من مسار مختلف.");
        store.Set(Key(store), report.Fingerprint);
    }

    private static bool IsScanError(Exception error) =>
        error is IOException or UnauthorizedAccessException or InvalidDataException or System.Security.SecurityException;

    internal static UnrealReport Scan(string root, string baseline, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        var results = new List<UnrealBinary>();
        bool incomplete = false;
        try
        {
            Identity.RequireNoLinks(root);
            var paths = new List<string>();
            // Inspect the root and standard Unreal platform folders only. Unity, Godot, and GameMaker
            // Windows exports generally place their executables directly in the game root.
            foreach (string path in Executables(root, options, token))
                paths.Add(path);
            int inspectedFolders = 0;
            foreach (string folder in Directory.EnumerateDirectories(root, "*", options).Prepend(root))
            {
                token.ThrowIfCancellationRequested();
                if (paths.Count > MaximumExecutables || inspectedFolders++ >= MaximumFolders)
                {
                    incomplete = true;
                    break;
                }
                if (Path.GetFileName(folder).Equals("Engine", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (string platform in new[] { "Win64", "Win32" })
                {
                    string bin = Path.Combine(folder, "Binaries", platform);
                    try
                    {
                        Identity.RequireNoLinks(bin);
                        if (Directory.Exists(bin)) paths.AddRange(Executables(bin, options, token));
                    }
                    catch (Exception e) when (IsScanError(e)) { incomplete = true; }
                }
            }
            if (paths.Count > MaximumExecutables) incomplete = true;
            foreach (string path in paths.Order(StringComparer.Ordinal).Take(MaximumExecutables))
            {
                try { results.Add(InspectFile(path, Path.GetRelativePath(root, path), token)); }
                catch (Exception e) when (IsScanError(e)) { incomplete = true; }
            }
        }
        catch (Exception e) when (IsScanError(e)) { incomplete = true; }
        var result = new UnrealReport(root, results.ToArray(), [], false, incomplete);
        return result with { Changed = baseline.Length > 0 && !incomplete && baseline != result.Fingerprint };
    }

    private static IEnumerable<string> Executables(string folder, EnumerationOptions options, CancellationToken token)
    {
        int count = 0;
        foreach (string path in Directory.EnumerateFiles(folder, "*.exe", options))
        {
            token.ThrowIfCancellationRequested();
            string name = Path.GetFileName(path);
            if (name.StartsWith("unins", StringComparison.OrdinalIgnoreCase)
                || name.Contains("CrashReport", StringComparison.OrdinalIgnoreCase)
                || name.Equals("UnityCrashHandler64.exe", StringComparison.OrdinalIgnoreCase)
                || name.Equals("UnityCrashHandler32.exe", StringComparison.OrdinalIgnoreCase)) continue;
            yield return path;
            if (++count > MaximumExecutables) yield break;
        }
    }
}
