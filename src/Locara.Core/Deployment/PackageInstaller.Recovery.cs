using System.Text;
using System.Text.Json;

namespace Locara.Core;

public static partial class PackageInstaller
{
    private const string PendingName = "live-install.pending.json";
    private enum InstallPhase { Preparing = 0, Applying = 1, Publishing = 2, Restored = 3, Restoring = 4 }
    private sealed record PendingInstall(string Id, string Destination, bool FoldPlugin,
        InstallPhase Phase = InstallPhase.Preparing, bool HadLive = false);

    private static void WritePhase(string journal, PendingInstall operation, InstallPhase phase) =>
        PublishTrialFile(journal, operation with { Phase = phase }, overwrite: true);

    private static bool SameDirectory(string left, string right) =>
        StringComparer.OrdinalIgnoreCase.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)));

    private static string? DestinationMismatch(ProjectStore project, string previous)
    {
        string selected = project.Info.Source;
        if (!string.IsNullOrWhiteSpace(selected) && (Directory.Exists(selected) || File.Exists(selected)))
        {
            selected = ResolveInstallDestination(project);
            if (SameDirectory(previous, selected)) return null;
        }
        return $"يوجد سجل تثبيت لوجهة أخرى. استعد الأصل من صفحة التثبيت أولاً.\nالوجهة السابقة: {previous}\nالمصدر الحالي: {selected}";
    }

    private static void RequireDestination(ProjectStore project, string destination)
    {
        if (DestinationMismatch(project, destination) is { } warning)
            throw new InvalidOperationException(warning);
    }

    private static void ValidateReceipt(InstallReceipt receipt, CancellationToken cancellation)
    {
        if (string.IsNullOrWhiteSpace(receipt.Destination) || !Path.IsPathFullyQualified(receipt.Destination)
            || receipt.Changes is not { Count: > 0 })
            throw new InvalidDataException("بيانات السجل غير مكتملة.");
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var change in receipt.Changes)
        {
            cancellation.ThrowIfCancellationRequested();
            if (change == null || string.IsNullOrWhiteSpace(change.Path)
                || !IsReceiptHash(change.LocalizedHash)
                || (change.OriginalHash != "" && !IsReceiptHash(change.OriginalHash))
                || !paths.Add(Resolve(receipt.Destination, change.Path)))
                throw new InvalidDataException("بيانات ملفات السجل غير صالحة.");
        }
    }

    internal static void RequireMatchingReceipt(InstallReceipt receipt, string destination, CancellationToken cancellation)
    {
        ValidateReceipt(receipt, cancellation);
        if (!SameDirectory(receipt.Destination, destination))
            throw new InvalidDataException($"وجهة الإيصال تختلف عن الوجهة المؤكدة.\n{receipt.Destination}\n{destination}");
    }

    // Only the operation ID is used to locate local backups. Never follow staging paths from JSON.
    private static PendingInstall? FindInterruptedInstallation(ProjectStore project)
    {
        string journal = Resolve(project.DirectoryPath, PendingName);
        string[] candidates = Directory.GetDirectories(project.DirectoryPath, "live-install-next-*");
        if (candidates.Length > 1)
            throw new InvalidDataException("توجد أكثر من عملية تثبيت معلقة.");
        if (File.Exists(journal))
        {
            var operation = Read<PendingInstall>(journal);
            if (!Guid.TryParseExact(operation.Id, "N", out _) || !Enum.IsDefined(operation.Phase)
                || string.IsNullOrWhiteSpace(operation.Destination) || !Path.IsPathFullyQualified(operation.Destination)
                || candidates.Length == 1 && !SameDirectory(candidates[0], Resolve(project.DirectoryPath, "live-install-next-" + operation.Id)))
                throw new InvalidDataException("بيانات العملية غير صالحة.");
            return operation;
        }
        if (candidates.Length == 0) return null;
        // An older version may have crashed after writing the receipt and before promoting it.
        string id = Path.GetFileName(candidates[0])["live-install-next-".Length..];
        if (!Guid.TryParseExact(id, "N", out _))
            throw new InvalidDataException("مجلد تثبيت غير معروف.");
        var receipt = Read<InstallReceipt>(Resolve(candidates[0], ReceiptName));
        ValidateReceipt(receipt, default);
        return new(id, receipt.Destination, false, InstallPhase.Applying);
    }

    private static int RecoverInterruptedInstallation(ProjectStore project, string destination, CancellationToken cancellation)
    {
        var op = FindInterruptedInstallation(project);
        if (op == null || !SameDirectory(op.Destination, destination))
            throw new InvalidDataException("تغيّر سجل الاستعادة. أعد فتح المشروع.");
        string journal = Resolve(project.DirectoryPath, PendingName);
        string live = InPlaceReceiptDirectory(project);
        string next = Resolve(project.DirectoryPath, "live-install-next-" + op.Id);
        string previous = Resolve(project.DirectoryPath, "backups/live-install-prev-" + op.Id);
        string old = Resolve(previous, "old-receipt");
        string plugin = UnityClassicRtlPlugin.ReceiptDirectory(project);
        string savedPlugin = Resolve(previous, "plugin/standalone-receipt");
        int restored = 0;
        if (op.Phase != InstallPhase.Restored)
        {
            var records = new List<(string Directory, InstallReceipt Receipt)>();
            void Include(string directory)
            {
                var receipt = Read<InstallReceipt>(Resolve(directory, ReceiptName));
                RequireMatchingReceipt(receipt, destination, cancellation);
                records.Add((directory, receipt));
            }

            // The new receipt is durable before Applying. During Publishing either name may own it.
            if (op.Phase == InstallPhase.Applying || File.Exists(Resolve(next, ReceiptName)))
                Include(next);
            if (Directory.Exists(live)) Include(live);
            if ((op.HadLive || op.Phase == InstallPhase.Restoring) && !Directory.Exists(old) &&
                (!Directory.Exists(live) || op.Phase == InstallPhase.Publishing && !Directory.Exists(next)))
                throw new InvalidDataException("لم يُعثر على إيصال التثبيت السابق.");
            if (Directory.Exists(old)) Include(old);
            if (op.Phase == InstallPhase.Publishing && !File.Exists(Resolve(next, ReceiptName)) && !Directory.Exists(live))
                throw new InvalidDataException("لم يُعثر على إيصال التثبيت الجديد.");
            if (op.FoldPlugin) Include(Directory.Exists(savedPlugin) ? savedPlugin : plugin);

            // Rollback may have left a mixture of two localized versions. Preflight every target
            // against all known versions before writing, restoring each path only once.
            var pending = new List<FileReplacement>();
            string snapshot = Resolve(previous, "recovery-" + Guid.NewGuid().ToString("N"));
            var changes = records.SelectMany(record => record.Receipt.Changes.Select(change => (record.Directory, Change: change)));
            foreach (var group in changes.GroupBy(entry => Resolve(destination, entry.Change.Path), StringComparer.OrdinalIgnoreCase))
            {
                cancellation.ThrowIfCancellationRequested();
                string original = group.First().Change.OriginalHash;
                if (group.Any(entry => entry.Change.OriginalHash != original))
                    throw new InvalidDataException($"تختلف بصمات الأصل في إيصالات الاستعادة — {group.Key}");
                string current = File.Exists(group.Key) ? FileHash(group.Key, cancellation) : "";
                if (current == original) continue;
                var match = group.FirstOrDefault(entry => entry.Change.LocalizedHash == current);
                if (match.Change == null)
                    throw new IOException($"تغيّر الملف بعد التثبيت. راجع نسختك الحالية قبل الاستعادة — {group.Key}");
                string replacement = original == "" ? "" : Resolve(Path.Combine(match.Directory, "original"), match.Change.Path);
                if (original != "") Verify(replacement, original, cancellation);
                pending.Add(new(group.Key, replacement, Resolve(snapshot, match.Change.Path), current, original));
            }
            if (!File.Exists(journal)) PublishTrialFile(journal, op);
            restored = ApplyRestore(pending, snapshot, cancellation, () => RequireGameClosed(destination));
            WritePhase(journal, op, InstallPhase.Restored);
        }

        // Preserve the evidence after a recovery and permit resuming a partially archived operation.
        string archive = Resolve(project.DirectoryPath, "backups/interrupted-" + op.Id);
        Directory.CreateDirectory(archive);
        foreach (string directory in new[] { next, live, previous })
            if (Directory.Exists(directory)) Directory.Move(directory, Resolve(archive, Path.GetFileName(directory)));
        if (op.FoldPlugin && Directory.Exists(plugin))
            Directory.Move(plugin, Resolve(archive, "standalone-plugin"));
        File.Delete(journal);
        return restored;
    }

    private static string BindCopy(ProjectStore project, string destination, bool create = false)
    {
        string scope = new ProjectSettings(project).SourceScope;
        if (string.IsNullOrEmpty(scope))
        {
            // Some pre-scope projects have an empty source identifier.
            if (create)
                project.Execute("INSERT OR IGNORE INTO settings(key,value) VALUES('install-copy-id',$id)",
                    ("$id", Guid.NewGuid().ToString("N")));
            scope = project.Get("install-copy-id");
            if (scope.Length == 0) throw new InvalidOperationException("The selected project did not install this copy.");
        }
        string normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination)).ToUpperInvariant();
        return Identity.Hash(Encoding.UTF8.GetBytes(scope + "\n" + normalized));
    }

    // Both user interfaces enter here. Staged installs, Steam trials and live recovery have
    // separate ownership records and must not be interpreted as exported game copies.
    public static int RestoreCopy(ProjectStore project, string receiptDirectory, string? expectedDestination = null,
        CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(receiptDirectory);
        receiptDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(receiptDirectory));
        var receipt = ReadCopyMetadata<InstallReceipt>(receiptDirectory, ReceiptName);
        ValidateReceipt(receipt, cancellation);
        string destination = receipt.Destination;
        if (expectedDestination != null && (string.IsNullOrWhiteSpace(expectedDestination)
            || !SameDirectory(destination, expectedDestination)))
            throw new InvalidOperationException("اختر مجلد نسخة اللعبة المطابق لوجهة إيصال التثبيت.");
        bool legacy = receipt.CopyBinding == null;
        if (legacy && expectedDestination == null)
            throw new InvalidOperationException($"Legacy receipt. Verify the copy and specify --destination \"{destination}\".");
        if (!legacy && receipt.CopyBinding != BindCopy(project, destination))
            throw new InvalidOperationException("افتح المشروع ومصدر اللعبة اللذين استُخدما لتثبيت هذه النسخة. تحقّق من وجهة الإيصال.");

        string source = project.Info.Source;
        if (string.IsNullOrWhiteSpace(source) || !Path.IsPathFullyQualified(source)
            || !project.Query("SELECT scope FROM sources WHERE path=$path", row => row.GetString(0), ("$path", source))
                .Contains(new ProjectSettings(project).SourceScope))
            throw new InvalidOperationException("اختر مصدر اللعبة الأصلي في المشروع قبل استعادة النسخة.");
        Identity.RequireNoLinks(source);
        string sourceRoot = ResolveInstallDestination(project);
        if (!Directory.Exists(destination))
            throw new DirectoryNotFoundException($"لم يُعثر على مجلد النسخة المثبتة. تحقق من المسار: {destination}");
        if (Identity.Within(destination, receiptDirectory) || Identity.Within(receiptDirectory, destination)
            || Identity.Within(destination, source) || SameDirectory(destination, sourceRoot)
            || receipt.Changes.Any(change => Identity.Within(Resolve(destination, change.Path), source)))
            throw new InvalidOperationException("اختر نسخة لعبة منفصلة عن المصدر ومجلد الإيصال.");

        // Bound receipts can be kept separately. Check the original installation manifest when present.
        string package = Path.GetDirectoryName(receiptDirectory) ?? throw new InvalidDataException("Invalid receipt directory.");
        if (legacy || File.Exists(Path.Combine(package, ManifestName)))
        {
            var install = ReadCopyMetadata<InstallManifest>(package, ManifestName);
            if (install.Changes == null || !receipt.Changes.SequenceEqual(install.Changes))
                throw new InvalidDataException("لا تتطابق ملفات الإيصال مع سجل تثبيت الحزمة. اختر الإيصال الأصلي.");
        }
        if (legacy)
        {
            // A legacy receipt has no project ID. Require independent confirmation, both
            // manifests and agreement with the source files for every replaced original.
            var metadata = ReadCopyMetadata<JsonElement>(package, "manifest.json");
            if (metadata.ValueKind != JsonValueKind.Object || !metadata.TryGetProperty("project", out var name)
                || name.ValueKind != JsonValueKind.String || name.GetString() != project.Info.Name)
                throw new InvalidOperationException("افتح المشروع الذي أُنشئت منه الحزمة القديمة.");
            foreach (var change in receipt.Changes)
            {
                cancellation.ThrowIfCancellationRequested();
                if (change.OriginalHash.Length != 0)
                    Verify(Resolve(sourceRoot, change.Path), change.OriginalHash, cancellation);
            }
        }

        RequireGameClosed(destination);
        return RestoreReceipt(receiptDirectory, receipt, cancellation, () => RequireGameClosed(destination));
    }

    private static T ReadCopyMetadata<T>(string directory, string file)
    {
        string path = Resolve(directory, file);
        try { return Read<T>(path); }
        catch (Exception error) when (error is JsonException or InvalidDataException or FileNotFoundException or DirectoryNotFoundException)
        {
            throw new InvalidDataException($"ملف الاستعادة مفقود أو تالف. اختر مجلد الإيصال والحزمة الأصليين: {path}", error);
        }
    }
}
