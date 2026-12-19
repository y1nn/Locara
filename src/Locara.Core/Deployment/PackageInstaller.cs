using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Locara.Core;

public record PackageChange(string Path, string OriginalHash, string LocalizedHash);
public record InstallManifest(string Payload, IReadOnlyList<PackageChange> Changes);
public record InstallReceipt(string Destination, IReadOnlyList<PackageChange> Changes)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? CopyBinding { get; init; }
}
public record InstallResult(string ReceiptDirectory, int Files)
{
    public bool PatchCleanupIncomplete { get; init; }
}
public record InPlaceInstallState(
    string Destination,
    string ReceiptDirectory,
    int Files,
    DateTimeOffset InstalledAt,
    string Engine,
    string Summary,
    bool ModifiedExternally,
    int ModifiedCount)
{
    // Null means the previous installer did not record this information. Empty denotes the original slot.
    public string? InstalledLocale { get; init; }
    public string? PlayerPackageId { get; init; }
}

public enum InPlaceInstallHealth { Absent, VerifiedRestored, Installed, ModifiedExternally, RecoveryRequired, DifferentDestination }

public sealed record InPlaceInstallInspection(
    InPlaceInstallHealth Health, InPlaceInstallState? State, string Diagnostic, string ReceiptDirectory)
{
    public string? RestoreDestination { get; init; } = State?.Destination;
}

public static partial class PackageInstaller
{
    private const string ManifestName = "install.json";
    private const string ReceiptName = "receipt.json";
    private const string MetaName = "meta.json";
    private record InPlaceMeta(DateTimeOffset InstalledAt, string Engine, string Summary, string PackageDirectory,
        string? InstalledLocale = null, string? PlayerPackageId = null);

    internal static void WriteManifest(string staging, InstallManifest manifest) =>
        File.WriteAllText(Path.Combine(staging, ManifestName), JsonSerializer.Serialize(manifest));

    public static string InPlaceReceiptDirectory(ProjectStore project) =>
        Path.Combine(project.DirectoryPath, "live-install");

    public static bool IsLocaraPatchFilePath(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return false;
        string normalized = relativePath.Replace('\\', '/').TrimEnd('/');
        string fileName = Path.GetFileName(normalized);
        return fileName.Length > 0 && UnrealPakCodec.IsLocaraPatchPakName(fileName);
    }

    public static IReadOnlyList<string> FindProjectPatches(ProjectSettings settings, InPlaceInstallInspection inspection,
        string destination, CancellationToken cancellation = default) =>
        inspection.Health == InPlaceInstallHealth.Absent && inspection.State == null
        && settings.ScannedEngine == "unreal" && settings.ScannedSource == settings.Source
        && !string.IsNullOrWhiteSpace(destination)
            ? FindOrphanedLocaraPatches(destination, cancellation)
            : [];

    public static IReadOnlyList<string> FindOrphanedLocaraPatches(string destination) =>
        FindOrphanedLocaraPatches(destination, default);

    private static IReadOnlyList<string> FindOrphanedLocaraPatches(string destination, CancellationToken cancellation)
    {
        if (string.IsNullOrWhiteSpace(destination) || !Directory.Exists(destination))
            return [];
        string root = Path.GetFullPath(destination);
        Identity.RequireNoLinks(root);
        var found = new List<string>();
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = true
        };
        foreach (string file in Directory.EnumerateFiles(root, "*_P.pak", options))
        {
            cancellation.ThrowIfCancellationRequested();
            string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (!IsLocaraPatchFilePath(relative)) continue;
            try { Identity.RequireNoLinks(file); }
            catch (IOException) { continue; }
            found.Add(relative);
        }
        found.Sort(StringComparer.OrdinalIgnoreCase);
        return found;
    }

    private static void RequireReviewedPatches(IReadOnlyList<string> current, IReadOnlyList<string> reviewed)
    {
        if (!current.SequenceEqual(reviewed, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("تغيّرت ملفات التعريب القديمة. راجع القائمة مجددًا قبل المتابعة.");
    }

    public static int RemoveReviewedPatches(ProjectStore project, string destination, IReadOnlyList<string> reviewed,
        CancellationToken cancellation = default)
    {
        using var operation = LockInPlace(project);
        RequireDestination(project, destination);
        var current = FindProjectPatches(new ProjectSettings(project), InspectForInstall(project, cancellation), destination, cancellation);
        RequireReviewedPatches(current, reviewed);
        return RemoveOrphanedLocaraPatches(destination, current, cancellation);
    }

    public static int RemoveOrphanedLocaraPatches(string destination, IReadOnlyList<string> relativePaths,
        CancellationToken cancellation = default)
    {
        if (relativePaths.Count == 0) return 0;
        string root = Path.GetFullPath(destination);
        Identity.RequireNoLinks(root);

        var targets = new HashSet<string>(OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (string relative in relativePaths)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!IsLocaraPatchFilePath(relative))
                throw new InvalidOperationException("يُسمح بإزالة ملفات تعديل Locara فقط (*_Locara_P.pak) — " + relative);
            string target = Resolve(root, relative);
            if (Directory.Exists(target))
                throw new IOException("مسار حزمة التعريب القديمة يشير إلى مجلد — " + target);
            if (!File.Exists(target)) continue;
            if ((File.GetAttributes(target) & FileAttributes.ReadOnly) != 0)
                throw new UnauthorizedAccessException("أزل سمة القراءة فقط عن حزمة التعريب القديمة ثم أعد المحاولة — " + target);
            targets.Add(target);
        }

        // Rename within the same directory so a later failure can restore every staged file.
        var staged = new Stack<(string Target, string Pending)>();
        try
        {
            foreach (string target in targets)
            {
                cancellation.ThrowIfCancellationRequested();
                RequireGameClosed(root);
                Identity.RequireNoLinks(target);
                string pending = Path.Combine(Path.GetDirectoryName(target)!,
                    $".locara-cleanup-{Guid.NewGuid():N}.pending");
                try { File.Move(target, pending); }
                catch (IOException error) when (IsSharingViolation(error))
                {
                    throw new IOException("أغلق اللعبة وأي نافذة تستخدم حزمة التعريب القديمة ثم أعد المحاولة — " + target, error);
                }
                staged.Push((target, pending));
            }
            cancellation.ThrowIfCancellationRequested();
        }
        catch (Exception failure)
        {
            var rollbackErrors = new List<Exception>();
            foreach (var (target, pending) in staged)
            {
                try
                {
                    Identity.RequireNoLinks(target);
                    Identity.RequireNoLinks(pending);
                    File.Move(pending, target);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    rollbackErrors.Add(new IOException($"تعذّرت استعادة الحزمة {target} من {pending}.", error));
                }
            }
            if (rollbackErrors.Count > 0)
                throw new IOException(string.Join(Environment.NewLine, rollbackErrors.Select(error => error.Message)),
                    new AggregateException([failure, .. rollbackErrors]));
            throw;
        }

        // Every approved patch is now inactive. Never undo some renames after deletion starts.
        foreach (var (_, pending) in staged)
        {
            try
            {
                Identity.RequireNoLinks(pending);
                File.Delete(pending);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"تعذّر حذف نسخة الحزمة المؤقتة {pending}: {error.Message}");
            }
        }
        return staged.Count;
    }

    public static string ResolveInstallDestination(ProjectStore project)
    {
        string source = project.Info.Source;
        if (string.IsNullOrWhiteSpace(source))
            throw new InvalidOperationException("اختر مجلد اللعبة أولاً.");
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        if (Directory.Exists(full)) return full;
        if (File.Exists(full))
            return Path.GetDirectoryName(full) ?? throw new DirectoryNotFoundException("تعذّر تحديد مجلد اللعبة المصدر.");
        throw new DirectoryNotFoundException("مجلد اللعبة المصدر غير موجود: " + full);
    }

    public static InPlaceInstallState? GetInPlaceStatus(ProjectStore project, CancellationToken cancellation = default) =>
        InspectInPlaceStatus(project, cancellation).State;

    public static InPlaceInstallInspection InspectInPlaceStatus(ProjectStore project, CancellationToken cancellation = default) =>
        InspectInPlaceStatus(project, cancellation, null);

    private static InPlaceInstallInspection InspectInPlaceStatus(ProjectStore project, CancellationToken cancellation,
        List<PackageChange>? localizedChanges)
    {
        cancellation.ThrowIfCancellationRequested();
        string liveDir = InPlaceReceiptDirectory(project);
        string receiptPath = Path.Combine(liveDir, ReceiptName);
        InPlaceInstallInspection Recovery(string reason) => new(InPlaceInstallHealth.RecoveryRequired, null,
            $"تعذّر التحقق من سجل التثبيت ({reason}). حُفظت النسخة الاحتياطية للاستعادة في المجلد التالي:\n{liveDir}", liveDir);

        InstallReceipt receipt;
        try
        {
            var interrupted = FindInterruptedInstallation(project);
            if (interrupted != null)
                return new InPlaceInstallInspection(InPlaceInstallHealth.RecoveryRequired, null,
                    "لم تكتمل عملية التثبيت أو الاستعادة.\n" + (DestinationMismatch(project, interrupted.Destination) ??
                        $"الوجهة المسجلة:\n{interrupted.Destination}\nاستعد الأصل قبل أي تثبيت جديد."), liveDir)
                { RestoreDestination = interrupted.Destination };
            Identity.RequireNoLinks(receiptPath);
            try { receipt = Read<InstallReceipt>(receiptPath); }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                if (Directory.Exists(liveDir))
                {
                    foreach (string entry in Directory.EnumerateFileSystemEntries(liveDir))
                    {
                        Identity.RequireNoLinks(entry);
                        if (Path.GetFileName(entry) != "original" || !Directory.Exists(entry)
                            || Directory.EnumerateFileSystemEntries(entry).Any())
                            return Recovery("السجل مفقود وتوجد ملفات من تثبيت سابق");
                    }
                }
                return new(InPlaceInstallHealth.Absent, null, "", liveDir);
            }

            ValidateReceipt(receipt, cancellation);
            if (DestinationMismatch(project, receipt.Destination) is { } warning)
                return new InPlaceInstallInspection(InPlaceInstallHealth.DifferentDestination, null, warning, liveDir)
                { RestoreDestination = receipt.Destination };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException
            or InvalidDataException or ArgumentException or NotSupportedException)
        {
            return Recovery("السجل تالف أو يتعذّر قراءته");
        }

        int localized = 0, external = 0;
        foreach (var change in receipt.Changes)
        {
            cancellation.ThrowIfCancellationRequested();
            string target = Resolve(receipt.Destination, change.Path);
            bool isAdded = change.OriginalHash.Length == 0;
            if (!File.Exists(target))
            {
                if (!isAdded) external++;
                continue;
            }
            string hash = FileHash(target, cancellation);
            if (hash == change.LocalizedHash)
            {
                localized++;
                localizedChanges?.Add(change);
            }
            else if (hash != change.OriginalHash) external++;
        }
        // If all game files already match OriginalHash (e.g., Steam verified integrity), treat as cleanly restored.
        if (localized == 0 && external == 0) return new(InPlaceInstallHealth.VerifiedRestored, null, "", liveDir);

        InPlaceMeta? meta = null;
        string metaPath = Path.Combine(liveDir, MetaName);
        if (File.Exists(metaPath))
        {
            try { meta = Read<InPlaceMeta>(metaPath); }
            catch (Exception error) when (error is IOException or JsonException or InvalidDataException) { }
        }
        var state = new InPlaceInstallState(
            receipt.Destination,
            liveDir,
            receipt.Changes.Count,
            meta?.InstalledAt ?? File.GetLastWriteTimeUtc(receiptPath),
            meta?.Engine ?? "",
            meta?.Summary ?? "",
            external > 0,
            external) { InstalledLocale = meta?.InstalledLocale, PlayerPackageId = meta?.PlayerPackageId };
        return new(external > 0 ? InPlaceInstallHealth.ModifiedExternally : InPlaceInstallHealth.Installed, state, "", liveDir);
    }

    private static bool IsReceiptHash(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

    internal static FileStream LockInPlace(ProjectStore project)
    {
        string path = Resolve(project.DirectoryPath, "live-install.lock");
        return new(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
    }

    internal static InPlaceInstallInspection RequireNoPendingRecovery(ProjectStore project, CancellationToken cancellation)
    {
        var inspection = InspectInPlaceStatus(project, cancellation);
        if (inspection.Health is InPlaceInstallHealth.RecoveryRequired or InPlaceInstallHealth.DifferentDestination)
            throw new InvalidOperationException(inspection.Diagnostic);
        return inspection;
    }

    private static InPlaceInstallInspection InspectForInstall(ProjectStore project, CancellationToken cancellation)
    {
        var inspection = RequireNoPendingRecovery(project, cancellation);
        if (inspection.Health == InPlaceInstallHealth.ModifiedExternally)
            throw new InvalidOperationException("تغيّرت ملفات اللعبة خارجياً (مثل تحديث رسمي للعبة). اعتمد التحديث وأعد فحص الملفات أولاً.");
        return inspection;
    }

    public static InstallResult InstallInPlace(ProjectStore project, string package,
        string engine = "", string summary = "", CancellationToken cancellation = default,
        bool replaceExistingLocaraPatches = false) =>
        InstallChecked(project, package, engine, summary, cancellation, replaceExistingLocaraPatches, null);

    internal static InstallResult InstallChecked(ProjectStore project, string package, string engine, string summary,
        CancellationToken cancellation, bool replaceExistingLocaraPatches, InstallManifest? validated,
        IReadOnlyList<PackageChange>? expectedInstalled = null, Action? afterRestore = null,
        string? installedLocale = null, string? playerPackageId = null)
    {
        using var operation = LockInPlace(project);
        var current = InspectForInstall(project, cancellation);
        if (expectedInstalled != null)
        {
            if (current.Health != InPlaceInstallHealth.Installed || current.State is not { } state
                || validated == null || afterRestore == null || replaceExistingLocaraPatches
                || state.Engine != engine || state.Summary != summary
                || (state.PlayerPackageId != null && state.PlayerPackageId != playerPackageId))
                throw new InvalidOperationException("تغيّر التثبيت. أعد الفحص قبل تبديل اللغة.");
            var receipt = Read<InstallReceipt>(Resolve(current.ReceiptDirectory, ReceiptName));
            if (!receipt.Changes.SequenceEqual(expectedInstalled))
                throw new InvalidOperationException("تغيّر التثبيت. أعد الفحص قبل تبديل اللغة.");
            foreach (var change in receipt.Changes)
            {
                string live = Resolve(state.Destination, change.Path);
                if (!File.Exists(live) || FileHash(live, cancellation) != change.LocalizedHash)
                    throw new InvalidOperationException("تغيّر التثبيت. أعد الفحص قبل تبديل اللغة.");
            }
        }
        else if (current.Health == InPlaceInstallHealth.Installed)
            throw new InvalidOperationException("التعريب مثبّت بالفعل داخل اللعبة. استخدم خيار التحديث أو استعد الملفات الأصلية أولاً.");
        return InstallReplacingReceipt(project, current, () =>
        {
            afterRestore?.Invoke();
            return (package, engine, summary, installedLocale, playerPackageId);
        }, false, cancellation, replaceExistingLocaraPatches, validated: validated);
    }

    public static int RestoreInPlace(ProjectStore project, CancellationToken cancellation = default) =>
        RestoreInPlaceCore(project, null, cancellation);

    // Explicit confirmation is tied to the exact destination shown to the user.
    public static int RestoreConfirmedDestination(ProjectStore project, string destination, CancellationToken cancellation = default) =>
        RestoreInPlaceCore(project, Path.GetFullPath(destination), cancellation);

    private static int RestoreInPlaceCore(ProjectStore project, string? confirmed, CancellationToken cancellation)
    {
        using var operation = LockInPlace(project);
        var inspection = InspectInPlaceStatus(project, cancellation);
        if (inspection.Health == InPlaceInstallHealth.Absent) return 0;
        if (inspection.Health == InPlaceInstallHealth.RecoveryRequired && inspection.RestoreDestination == null)
            throw new InvalidOperationException(inspection.Diagnostic);
        string liveDir = inspection.ReceiptDirectory;
        string destination = inspection.RestoreDestination ?? Read<InstallReceipt>(Resolve(liveDir, ReceiptName)).Destination;
        if (confirmed == null && DestinationMismatch(project, destination) is { } warning)
            throw new InvalidOperationException(warning);
        if (confirmed != null && !SameDirectory(confirmed, destination))
            throw new InvalidOperationException("تغيّرت وجهة الاستعادة بعد التأكيد.");
        RequireGameClosed(destination);
        if (inspection.Health == InPlaceInstallHealth.RecoveryRequired)
            return RecoverInterruptedInstallation(project, destination, cancellation);
        var receipt = Read<InstallReceipt>(Resolve(liveDir, ReceiptName));
        RequireMatchingReceipt(receipt, destination, cancellation);
        var op = new PendingInstall(Guid.NewGuid().ToString("N"), destination, false, InstallPhase.Restoring, HadLive: true);
        string journal = Resolve(project.DirectoryPath, PendingName);
        int restored = RestoreReceipt(liveDir, receipt, cancellation, () => RequireGameClosed(destination),
            () => PublishTrialFile(journal, op));
        WritePhase(journal, op, InstallPhase.Restored);
        Directory.Delete(liveDir, recursive: true);
        File.Delete(journal);
        return restored;
    }

    public static void ClearInPlaceRecord(ProjectStore project) =>
        ArchiveInPlaceRecord(project, confirmedDestination: null, CancellationToken.None);

    public static string AcceptExternalUpdate(ProjectStore project, string confirmedDestination,
        CancellationToken cancellation = default) =>
        ArchiveInPlaceRecord(project, Path.GetFullPath(confirmedDestination), cancellation);

    private static string ArchiveInPlaceRecord(ProjectStore project, string? confirmedDestination, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        using var operation = LockInPlace(project);
        var localized = new List<PackageChange>();
        var inspection = InspectInPlaceStatus(project, cancellation, localized);
        if (inspection.Health is InPlaceInstallHealth.RecoveryRequired or InPlaceInstallHealth.DifferentDestination)
            throw new InvalidOperationException(inspection.Diagnostic);
        if (confirmedDestination == null)
        {
            if (inspection.Health == InPlaceInstallHealth.Absent) return "";
            if (localized.Count != 0)
                throw new InvalidOperationException("ما زالت ملفات التعريب مثبّتة. استعد الأصل أو أكّد اعتماد التحديث الخارجي أولاً.");
        }
        else if (inspection.State is not { ModifiedExternally: true } state ||
                 !SameDirectory(confirmedDestination, state.Destination))
            throw new InvalidOperationException("تغيّرت حالة التثبيت أو وجهته. راجع حالة اللعبة مرة أخرى.");

        cancellation.ThrowIfCancellationRequested();
        string archive = Resolve(project.DirectoryPath, "backups/external-update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.GetDirectoryName(archive)!);
        // Keep the full receipt live until the final rename. After interruption a retry
        // skips already restored files and never treats external changes as replacements.
        if (localized.Count != 0)
        {
            string destination = inspection.State!.Destination;
            RequireGameClosed(destination);
            RestoreReceipt(inspection.ReceiptDirectory, new InstallReceipt(destination, localized), cancellation,
                () => RequireGameClosed(destination), () => RequireDestination(project, destination));
        }
        Directory.Move(inspection.ReceiptDirectory, archive);
        return archive;
    }

    public static (BuildResult Build, InstallResult Install, bool UpdatedExisting) DeployInPlace(
        ProjectStore project, string outputDirectory, bool final = true, string? password = null,
        CancellationToken cancellation = default, bool replaceExistingLocaraPatches = false) =>
        DeployCore(project, outputDirectory, final, password, cancellation, replaceExistingLocaraPatches, null);

    public static (BuildResult Build, InstallResult Install, bool UpdatedExisting) DeployReviewedInPlace(
        ProjectStore project, string outputDirectory, string destination, IReadOnlyList<string> patches,
        string? password, CancellationToken cancellation, string? reviewedLocale = null) =>
        DeployCore(project, outputDirectory, true, password, cancellation, patches.Count > 0, (destination, patches), reviewedLocale);

    private static (BuildResult Build, InstallResult Install, bool UpdatedExisting) DeployCore(
        ProjectStore project, string outputDirectory, bool final, string? password, CancellationToken cancellation,
        bool replaceExistingLocaraPatches, (string Destination, IReadOnlyList<string> Patches)? review, string? reviewedLocale = null)
    {
        using var operation = LockInPlace(project);
        var existing = InspectForInstall(project, cancellation);
        var settings = new ProjectSettings(project);
        var plugin = settings.IncludeClassicUnityRtlPlugin ? UnityClassicRtlPlugin.Inspect(project, cancellation) : null;
        if (plugin?.Status == UnityRtlPluginStatus.RecoveryRequired)
            throw new InvalidOperationException(plugin.Guidance);
        bool foldPlugin = plugin?.Status == UnityRtlPluginStatus.InstalledStandalone;
        BuildResult? build = null;
        var install = InstallReplacingReceipt(project, existing, () =>
        {
            var service = new ProjectService(project);
            var plan = service.Preview(final, password, cancellation);
            if (plan.PlayerLocale == null || (reviewedLocale != null
                && !string.Equals(plan.PlayerLocale, reviewedLocale, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("لغة الاستبدال المحددة غير متاحة. اختر لغة متاحة ثم أعد المحاولة.");
            if (plan.ChangedFiles.Count == 0)
                throw new InvalidOperationException("لا توجد ترجمات معتمدة أو تغييرات مؤهلة للتثبيت.");
            build = service.Build(outputDirectory, final, password, cancellation, plan, overlayOnly: true);
            project.LastOutput = build.Directory;
            return (build.Directory, settings.ScannedEngine,
                plan.Notice.Length > 0 ? plan.Notice : $"{build.Translations} نص مترجم", plan.PlayerLocale, null);
        }, foldPlugin, cancellation, replaceExistingLocaraPatches, review);
        return (build!, install, existing.Health == InPlaceInstallHealth.Installed);
    }

    private static InstallResult InstallReplacingReceipt(ProjectStore project, InPlaceInstallInspection existing,
        Func<(string Package, string Engine, string Summary, string? Locale, string? PlayerId)> prepare, bool foldPlugin, CancellationToken cancellation,
        bool replaceExistingLocaraPatches = false, (string Destination, IReadOnlyList<string> Patches)? review = null,
        InstallManifest? validated = null)
    {
        string destination = ResolveInstallDestination(project);
        if (review is { } reviewed) RequireDestination(project, reviewed.Destination);
        RequireGameClosed(destination);
        // Freeze the approved paths before staging. Never discover new deletion targets after publishing.
        IReadOnlyList<string> patches = replaceExistingLocaraPatches
            ? FindProjectPatches(new ProjectSettings(project), existing, destination, cancellation)
            : [];
        if (review is { } confirmed) RequireReviewedPatches(patches, confirmed.Patches);
        var approvedPaths = patches.ToHashSet(StringComparer.OrdinalIgnoreCase);
        string liveDir = existing.ReceiptDirectory;
        string id = Guid.NewGuid().ToString("N");
        string previous = Resolve(Path.Combine(project.DirectoryPath, "backups"), "live-install-prev-" + id);
        string next = Resolve(project.DirectoryPath, "live-install-next-" + id);
        RequireDestination(project, destination);
        if (foldPlugin)
            RequireDestination(project, Read<InstallReceipt>(Resolve(UnityClassicRtlPlugin.ReceiptDirectory(project), ReceiptName)).Destination);

        var operation = new PendingInstall(id, destination, foldPlugin, HadLive: existing.Health != InPlaceInstallHealth.Absent);
        string journal = Resolve(project.DirectoryPath, PendingName);
        PublishTrialFile(journal, operation);
        var undo = new Stack<Action>();
        int files;
        try
        {
            if (existing.Health == InPlaceInstallHealth.Installed)
                StageInstalledFiles(liveDir, previous, destination, undo, cancellation);
            if (foldPlugin)
            {
                // Keep the exact standalone binaries, config and receipt so even older plugin versions can be reinstated.
                string pluginDir = UnityClassicRtlPlugin.ReceiptDirectory(project);
                string pluginSnapshot = Path.Combine(previous, "plugin");
                StageInstalledFiles(pluginDir, pluginSnapshot, destination, undo, cancellation);
                string savedPlugin = Path.Combine(pluginSnapshot, "standalone-receipt");
                Directory.Move(pluginDir, savedPlugin);
                undo.Push(() => Directory.Move(savedPlugin, pluginDir));
            }

            var (package, engine, summary, locale, playerId) = prepare();
            RequireDestination(project, destination);
            void RestoreNewInstall()
            {
                RequireGameClosed(destination);
                // Roll back our staged in-place transaction, never a user-selected copy.
                var staged = Read<InstallReceipt>(Resolve(next, ReceiptName));
                RequireMatchingReceipt(staged, destination, default);
                RestoreReceipt(next, staged, default, () => RequireGameClosed(destination));
            }
            try
            {
                files = InstallVerified(package, destination, cancellation,
                    verifyClosed: () => RequireGameClosed(destination), receiptOverride: next,
                    beforeApply: () => WritePhase(journal, operation, InstallPhase.Applying),
                    replaceExistingLocaraPatches: approvedPaths.Count > 0, approvedPaths: approvedPaths, validated: validated).Files;
            }
            catch (AggregateException)
            {
                // Apply could only undo part of the new package. Its receipt covers every change.
                undo.Push(RestoreNewInstall);
                throw;
            }
            undo.Push(RestoreNewInstall);
            PublishTrialFile(Path.Combine(next, MetaName), new InPlaceMeta(
                DateTimeOffset.UtcNow, engine, summary, Path.GetFullPath(package), locale, playerId));
            cancellation.ThrowIfCancellationRequested();
            WritePhase(journal, operation, InstallPhase.Publishing);
            if (Directory.Exists(liveDir))
            {
                Directory.CreateDirectory(previous);
                string oldReceipt = Path.Combine(previous, "old-receipt");
                Directory.Move(liveDir, oldReceipt);
                undo.Push(() => Directory.Move(oldReceipt, liveDir));
            }
            Directory.Move(next, liveDir);
        }
        catch (Exception failure)
        {
            List<Exception> rollbackErrors = [];
            foreach (var revert in undo)
            {
                try { revert(); }
                catch (Exception error) { rollbackErrors.Add(error); }
            }
            if (rollbackErrors.Count > 0)
                throw new IOException($"تعذّر إكمال التراجع. احتفظ بنسخ الاستعادة في:\n{previous}\n{next}\n{liveDir}",
                    new AggregateException([failure, .. rollbackErrors]));
            TryDeleteStagingDirectory(next);
            TryDeleteStagingDirectory(previous);
            File.Delete(journal);
            throw;
        }
        File.Delete(journal);
        TryDeleteStagingDirectory(previous);
        var result = new InstallResult(liveDir, files);
        if (approvedPaths.Count == 0) return result;
        try
        {
            var installedReceipt = Read<InstallReceipt>(Resolve(liveDir, ReceiptName));
            approvedPaths.ExceptWith(installedReceipt.Changes.Select(c => c.Path.Replace('\\', '/')));
            if (approvedPaths.Count > 0)
                RemoveOrphanedLocaraPatches(destination, approvedPaths.ToArray(), cancellation);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
            or OperationCanceledException or JsonException or InvalidDataException)
        {
            // The new receipt is already live. Report cleanup separately from installation failure.
            return result with { PatchCleanupIncomplete = true };
        }
        return result;
    }

    private static void StageInstalledFiles(string receiptDirectory, string snapshot, string destination, Stack<Action> undo,
        CancellationToken cancellation)
    {
        string receiptPath = Resolve(receiptDirectory, ReceiptName);
        Directory.CreateDirectory(snapshot);
        File.Copy(receiptPath, Path.Combine(snapshot, ReceiptName));
        string meta = Resolve(receiptDirectory, MetaName);
        if (File.Exists(meta)) File.Copy(meta, Path.Combine(snapshot, MetaName));

        var receipt = Read<InstallReceipt>(Path.Combine(snapshot, ReceiptName));
        RequireMatchingReceipt(receipt, destination, cancellation);
        var pending = PrepareRestore(receipt, receiptDirectory, Path.Combine(snapshot, "localized"), cancellation);
        SnapshotForRestore(pending, cancellation);
        foreach (var file in pending)
        {
            cancellation.ThrowIfCancellationRequested();
            RequireGameClosed(receipt.Destination);
            Replace(file.Target, file.Replacement, file.Before, file.After);
            undo.Push(() =>
            {
                RequireGameClosed(receipt.Destination);
                Replace(file.Target, file.Rollback, file.After, file.Before);
            });
        }
    }

    private static void TryDeleteStagingDirectory(string path)
    {
        // The deployment has committed or rolled back. Cleanup cannot change that outcome.
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"تعذّر حذف مجلد التثبيت المؤقت {path}: {error.Message}");
        }
    }

    public static string? FindRunningExecutableIn(string gameDirectory)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(gameDirectory) || !Directory.Exists(gameDirectory))
            return null;
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameDirectory));
        var processes = Process.GetProcesses();
        try
        {
            foreach (var process in processes)
            {
                try
                {
                    string? image = TryGetProcessImagePath(process.Id);
                    if (image != null && Identity.Within(image, root))
                        return Path.GetFileName(image);
                }
                catch { }
            }
            return null;
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
    }

    internal static void RequireGameClosed(string gameDirectory)
    {
        string? running = FindRunningExecutableIn(gameDirectory);
        if (running != null)
            throw new InvalidOperationException($"أغلق اللعبة ({running}) أولاً قبل تعديل أو استعادة ملفاتها.");
    }

    internal static string? TryGetProcessImagePath(int processId)
    {
        if (!OperatingSystem.IsWindows() || processId <= 4) return null;
        const uint processQueryLimitedInformation = 0x1000;
        nint handle = OpenProcess(processQueryLimitedInformation, false, processId);
        if (handle == 0) return null;
        try
        {
            var buffer = new char[1024];
            uint size = (uint)buffer.Length;
            if (!QueryFullProcessImageName(handle, 0, buffer, ref size) || size == 0)
                return null;
            return new string(buffer, 0, (int)size);
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenProcess(uint desiredAccess, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(nint process, uint flags, [Out] char[] exeName, ref uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(nint handle);

    public static InstallResult Install(ProjectStore project, string package, string copy, CancellationToken cancellation = default) =>
        Install(project, package, copy, cancellation, replaceExistingLocaraPatches: false);

    internal static InstallResult Install(ProjectStore project, string package, string copy, CancellationToken cancellation,
        bool replaceExistingLocaraPatches)
    {
        string source = project.Info.Source;
        if (string.IsNullOrEmpty(source)) throw new InvalidOperationException("Open the project that built this package.");
        return InstallVerified(package, copy, cancellation, source: source, copyBinding: BindCopy(project, copy, create: true),
            replaceExistingLocaraPatches: replaceExistingLocaraPatches);
    }

    internal static InstallResult InstallTrial(string package, string target, string journal,
        Action verifyClosed, CancellationToken cancellation) =>
        InstallVerified(package, target, cancellation, journal: journal, verifyClosed: verifyClosed);

    internal static InstallResult InstallGenericTrial(string package, string target, string journal,
        Action verifyClosed, CancellationToken cancellation) =>
        InstallVerified(package, target, cancellation, verifyClosed: verifyClosed, receiptOverride: journal);

    internal static InstallResult InstallToReceipt(string package, string target, string receiptDirectory, CancellationToken cancellation) =>
        InstallVerified(package, target, cancellation, verifyClosed: () => RequireGameClosed(target), receiptOverride: receiptDirectory);

    private static InstallResult InstallVerified(string package, string copy, CancellationToken cancellation,
        string? source = null, string? journal = null, Action? verifyClosed = null, string? receiptOverride = null,
        string? copyBinding = null, Action? beforeApply = null, bool replaceExistingLocaraPatches = false,
        IReadOnlySet<string>? approvedPaths = null, InstallManifest? validated = null)
    {
        bool CanReplace(string path) => replaceExistingLocaraPatches && IsLocaraPatchFilePath(path)
            && (approvedPaths == null || approvedPaths.Contains(path.Replace('\\', '/')));
        package = Path.GetFullPath(package);
        copy = Path.GetFullPath(copy);
        Identity.RequireNoLinks(package);
        Identity.RequireNoLinks(copy);
        if (!Directory.Exists(copy)) throw new DirectoryNotFoundException("Choose the directory of the game copy.");
        if (Identity.Within(copy, package) || Identity.Within(package, copy))
            throw new IOException("The exported package and the game copy must be in separate directories.");

        var manifest = validated ?? Read<InstallManifest>(Path.Combine(package, ManifestName));
        if (manifest.Changes.Count == 0) throw new InvalidOperationException("This export has no translated changes to install.");
        if (journal != null) StarTruckerDisplay.ValidateTrialChanges(manifest.Changes);
        string payload = manifest.Payload == "." ? package : Resolve(package, manifest.Payload);

        var targets = manifest.Changes.Select(change =>
        {
            string target = Resolve(copy, change.Path);
            if (source != null && Identity.Within(target, source))
                throw new IOException("Choose a separate game copy.");
            return (Change: change, Target: target, Localized: Resolve(payload, change.Path));
        }).ToList();

        if (targets.Select(item => item.Target).Distinct(StringComparer.OrdinalIgnoreCase).Count() != targets.Count)
            throw new InvalidDataException("Duplicate installation paths.");

        // Verify all files before the first change. Preserve backups separately from the game.
        foreach (var item in targets)
        {
            cancellation.ThrowIfCancellationRequested();
            if (item.Change.OriginalHash.Length == 0)
            {
                if (File.Exists(item.Target))
                {
                    if (!CanReplace(item.Change.Path))
                        throw new IOException("ملف التعديل موجود بالفعل في اللعبة. أزله أو استعد الأصل أولاً — " + item.Change.Path);
                    Identity.RequireNoLinks(item.Target);
                }
            }
            else
            {
                Verify(item.Target, item.Change.OriginalHash, cancellation);
            }
            Verify(item.Localized, item.Change.LocalizedHash, cancellation);
        }
        string receipt = journal ?? receiptOverride ?? Path.Combine(package, "installation-" + Guid.NewGuid().ToString("N"));
        string backup = Path.Combine(receipt, "original");
        Identity.RequireNoLinks(backup);
        Directory.CreateDirectory(backup);
        foreach (var item in targets)
        {
            cancellation.ThrowIfCancellationRequested();
            if (item.Change.OriginalHash.Length == 0) continue;
            string path = Resolve(backup, item.Change.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            try
            {
                if (journal == null && receiptOverride == null) File.Copy(item.Target, path);
                else
                {
                    using var input = File.OpenRead(item.Target);
                    using var output = File.Open(path, FileMode.Create, FileAccess.Write, FileShare.None);
                    Containers.Copy(input, output, input.Length, cancellation);
                    output.Flush(flushToDisk: true);
                }
            }
            catch (IOException error) when (IsSharingViolation(error))
            {
                throw new IOException("الملف قيد الاستخدام من برنامج آخر أو من اللعبة. أغلق اللعبة وأي نافذة تستخدم الملف ثم أعد المحاولة — " + item.Target, error);
            }
            Verify(path, item.Change.OriginalHash, cancellation);
        }
        PublishTrialFile(Path.Combine(receipt, ReceiptName), new InstallReceipt(copy, manifest.Changes) { CopyBinding = copyBinding });
        beforeApply?.Invoke();

        verifyClosed?.Invoke();
        Apply(targets.Select(item => new FileReplacement(item.Target, item.Localized, Resolve(backup, item.Change.Path),
            item.Change.OriginalHash, item.Change.LocalizedHash,
            ReplaceExisting: item.Change.OriginalHash.Length == 0 && CanReplace(item.Change.Path))),
            cancellation, verifyClosed);
        return new(receipt, targets.Count);
    }

    internal static InstallReceipt? ReadTrial(string directory)
    {
        string path = Path.Combine(directory, ReceiptName);
        Identity.RequireNoLinks(path);
        if (!File.Exists(path)) return null;
        var receipt = Read<InstallReceipt>(path);
        ValidateReceipt(receipt, default);
        return receipt;
    }

    internal static void RestoreTrial(string directory, InstallReceipt receipt, Action verifyClosed)
    {
        StarTruckerDisplay.ValidateTrialChanges(receipt.Changes);
        RestoreTrialCore(directory, receipt, verifyClosed);
    }

    internal static void RestoreGenericTrial(string directory, InstallReceipt receipt, Action verifyClosed) =>
        RestoreTrialCore(directory, receipt, verifyClosed);

    private static void RestoreTrialCore(string directory, InstallReceipt receipt, Action verifyClosed)
    {
        var issues = new List<string>();
        foreach (var change in receipt.Changes)
        {
            try
            {
                verifyClosed();
                string target = Resolve(receipt.Destination, change.Path);
                if (change.OriginalHash.Length == 0)
                {
                    if (!File.Exists(target)) continue;
                    Replace(target, "", change.LocalizedHash, "");
                    continue;
                }
                string current = FileHash(target);
                if (current == change.OriginalHash) continue;
                string backup = Resolve(Path.Combine(directory, "original"), change.Path);
                Verify(backup, change.OriginalHash);
                Replace(target, backup, change.LocalizedHash, change.OriginalHash);
                Verify(target, change.OriginalHash);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                issues.Add(change.Path + " — " + error.Message);
            }
        }
        if (issues.Count > 0)
            throw new IOException(string.Join('\n', issues) + "\nالنسخ الاحتياطية: " + Path.Combine(directory, "original"));
        File.Delete(Path.Combine(directory, ReceiptName));
    }

    internal static void PublishTrialFile<T>(string path, T data, bool overwrite = false)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = File.Open(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, data);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    internal static int RestoreReceipt(string receiptDirectory, InstallReceipt receipt, CancellationToken cancellation,
        Action? verifyClosed = null, Action? beforeApply = null)
    {
        ValidateReceipt(receipt, cancellation);
        if (File.Exists(Path.Combine(receiptDirectory, "trial.lock")))
            throw new InvalidOperationException("استخدم استعادة تجربة Steam داخل Locara.");
        string beforeRestore = Path.Combine(receiptDirectory, "restore-" + Guid.NewGuid().ToString("N"));
        var pending = PrepareRestore(receipt, receiptDirectory, beforeRestore, cancellation);
        return ApplyRestore(pending, beforeRestore, cancellation, verifyClosed, beforeApply);
    }

    private static int ApplyRestore(List<FileReplacement> pending, string beforeRestore, CancellationToken cancellation,
        Action? verifyClosed = null, Action? beforeApply = null)
    {
        bool rollbackIncomplete = false;
        try
        {
            SnapshotForRestore(pending, cancellation);
            beforeApply?.Invoke();
            try { Apply(pending, cancellation, verifyClosed); }
            catch (AggregateException error)
            {
                rollbackIncomplete = true;
                throw new IOException($"تعذّر إكمال التراجع. تجد نسخ ما قبل الاستعادة في {beforeRestore}", error);
            }
            return pending.Count;
        }
        finally
        {
            if (!rollbackIncomplete && Directory.Exists(beforeRestore))
                Directory.Delete(beforeRestore, recursive: true);
        }
    }

    private sealed record FileReplacement(string Target, string Replacement, string Rollback, string Before, string After, bool ReplaceExisting = false);

    private static List<FileReplacement> PrepareRestore(InstallReceipt receipt, string receiptDirectory,
        string beforeRestore, CancellationToken cancellation)
    {
        string backup = Path.Combine(receiptDirectory, "original");
        var pending = new List<FileReplacement>();
        foreach (var change in receipt.Changes)
        {
            cancellation.ThrowIfCancellationRequested();
            string target = Resolve(receipt.Destination, change.Path);
            if (change.OriginalHash.Length == 0)
            {
                if (!File.Exists(target)) continue;
                string addedHash = FileHash(target, cancellation);
                if (addedHash != change.LocalizedHash)
                    throw new IOException($"تغيّر الملف بعد التثبيت. راجع نسختك الحالية قبل الاستعادة — {target}");
                pending.Add(new(target, "", Resolve(beforeRestore, change.Path), change.LocalizedHash, ""));
                continue;
            }
            string hash = FileHash(target, cancellation);
            if (hash == change.OriginalHash) continue;
            if (hash != change.LocalizedHash)
                throw new IOException($"تغيّر الملف بعد التثبيت. راجع نسختك الحالية قبل الاستعادة — {target}");
            string original = Resolve(backup, change.Path);
            Verify(original, change.OriginalHash, cancellation);
            pending.Add(new(target, original, Resolve(beforeRestore, change.Path), change.LocalizedHash, change.OriginalHash));
        }
        return pending;
    }

    private static void SnapshotForRestore(IEnumerable<FileReplacement> pending, CancellationToken cancellation)
    {
        foreach (var file in pending)
        {
            cancellation.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Path.GetDirectoryName(file.Rollback)!);
            try
            {
                using var input = File.OpenRead(file.Target);
                using var output = new FileStream(file.Rollback, FileMode.CreateNew, FileAccess.Write);
                Containers.Copy(input, output, input.Length, cancellation);
            }
            catch (IOException error) when (IsSharingViolation(error))
            {
                throw new IOException("الملف قيد الاستخدام من برنامج آخر أو من اللعبة. أغلق اللعبة وأي نافذة تستخدم الملف ثم أعد المحاولة — " + file.Target, error);
            }
            Verify(file.Rollback, file.Before, cancellation);
        }
    }

    private static void Apply(IEnumerable<FileReplacement> files,
        CancellationToken cancellation, Action? verifyClosed = null)
    {
        var completed = new Stack<(string Target, string Rollback, string Expected, string Original)>();
        try
        {
            foreach (var file in files)
            {
                cancellation.ThrowIfCancellationRequested();
                verifyClosed?.Invoke();
                Replace(file.Target, file.Replacement, file.Before, file.After, file.ReplaceExisting);
                completed.Push((file.Target, file.Rollback, file.After, file.Before));
            }
            // Cancellation during the last replacement still needs the rollback stack.
            cancellation.ThrowIfCancellationRequested();
        }
        catch
        {
            List<Exception> failures = [];
            foreach (var file in completed)
            {
                try
                {
                    verifyClosed?.Invoke();
                    Replace(file.Target, file.Rollback, file.Expected, file.Original);
                }
                catch (Exception failure) { failures.Add(failure); }
            }
            if (failures.Count > 0)
                throw new AggregateException("Some files could not be rolled back. Original copies remain in the receipt folder.", failures);
            throw;
        }
    }

    private static bool IsSharingViolation(IOException error) =>
        (error.HResult & 0xFFFF) is 32 or 33;

    private static void ClearReadOnlyIfPresent(string path)
    {
        if (!File.Exists(path)) return;
        var attrs = File.GetAttributes(path);
        if ((attrs & FileAttributes.ReadOnly) != 0)
            File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
    }

    private static void Replace(string target, string replacement, string before, string after, bool replaceExisting = false)
    {
        if (after.Length == 0)
        {
            if (!File.Exists(target)) return;
            Verify(target, before);
            try
            {
                ClearReadOnlyIfPresent(target);
                File.Delete(target);
            }
            catch (IOException error) when (IsSharingViolation(error))
            {
                throw new IOException("الملف قيد الاستخدام من برنامج آخر أو من اللعبة. أغلق اللعبة وأي نافذة تستخدم الملف ثم أعد المحاولة — " + target, error);
            }
            string? parent = Path.GetDirectoryName(target);
            if (string.Equals(Path.GetFileName(parent), "~mods", StringComparison.OrdinalIgnoreCase))
            {
                // Deleting an empty mods directory is optional after the file change has committed.
                try { Directory.Delete(parent!); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
            return;
        }

        string? targetDir = Path.GetDirectoryName(target);
        if (before.Length == 0 && !string.IsNullOrEmpty(targetDir))
            Directory.CreateDirectory(targetDir);

        string temporary = target + ".locara-" + Guid.NewGuid().ToString("N");
        try
        {
            File.Copy(replacement, temporary);
            ClearReadOnlyIfPresent(temporary);
            Verify(temporary, after);
            if (before.Length == 0)
            {
                if (File.Exists(target))
                {
                    if (!replaceExisting)
                        throw new IOException("ملف التعديل موجود بالفعل في الوجهة: " + target);
                    ClearReadOnlyIfPresent(target);
                    File.Replace(temporary, target, null);
                }
                else
                {
                    File.Move(temporary, target);
                }
            }
            else
            {
                Verify(target, before);
                ClearReadOnlyIfPresent(target);
                File.Replace(temporary, target, null);
            }
        }
        catch (IOException error) when (IsSharingViolation(error))
        {
            throw new IOException("الملف قيد الاستخدام من برنامج آخر أو من اللعبة. أغلق اللعبة وأي نافذة تستخدم الملف ثم أعد المحاولة — " + target, error);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static string Resolve(string root, string relative)
    {
        string path = Path.Combine(root, Identity.SafePath(relative));
        Identity.RequireNoLinks(path);
        return path;
    }

    internal static string FileHash(string path, CancellationToken cancellation = default)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            Containers.Copy(stream, Stream.Null, stream.Length, cancellation, checksum: hash);
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        catch (IOException error) when (IsSharingViolation(error))
        {
            throw new IOException("الملف قيد الاستخدام من برنامج آخر أو من اللعبة. أغلق اللعبة وأي نافذة تستخدم الملف ثم أعد المحاولة — " + path, error);
        }
    }

    private static void Verify(string path, string expected, CancellationToken cancellation = default)
    {
        if (!File.Exists(path) || FileHash(path, cancellation) != expected)
            throw new IOException("File is missing or differs from the expected version: " + path);
    }

    private static T Read<T>(string path) =>
        JsonSerializer.Deserialize<T>(File.ReadAllText(path)) ?? throw new InvalidDataException("Invalid package metadata.");
}
