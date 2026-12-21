using System.Text.Json;

namespace Locara.Core;

public sealed partial class ProjectService
{
    private static void InspectOutputFont(ResourceEntry entry, OutputVerification report, CancellationToken token)
    {
        if (!entry.Path.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase)
            && !entry.Path.EndsWith(".otf", StringComparison.OrdinalIgnoreCase)) return;
        if (entry.Size > 32 * 1024 * 1024 || !ArabicFontCatalog.SupportsLatinAndArabic(entry.Read(token)))
            report.Fonts = OutputCheck.Review;
        else if (report.Fonts == OutputCheck.Untested) report.Fonts = OutputCheck.Passed;
    }

    private void InspectOutputRows(List<Unit> rows, Dictionary<string, ResourceEntry> files, OutputEvidence evidence,
        OutputVerification report, CancellationToken token)
    {
        if (rows.Count == 0) return;
        string package = settings.ScannedPackage;
        string prefix = package.Length == 0 ? "" : package + " | ";
        bool mismatch = false, unreadable = false;
        foreach (var group in rows.GroupBy(row => row.Path, StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            if (!group.Key.StartsWith(prefix, StringComparison.Ordinal) || evidence.Routed) continue;
            string path = group.Key[prefix.Length..];
            var format = Formats.For(path);
            // These extensions also occur in ordinary text catalogs. Respect the reader
            // that actually extracted this file, including for archived text catalogs.
            if (format is SourceKeyValuesFormat or CreationStringTableFormat)
            {
                var scanned = store.Query("SELECT format FROM files WHERE active=1 AND path=$path",
                    r => r.GetString(0), ("$path", group.Key)).SingleOrDefault();
                format = scanned switch
                {
                    "strings" => StringsFormat.Instance,
                    "loc-txt" => LocalizationTextFormat.Instance,
                    _ when scanned == format.Name => format,
                    _ => null
                };
            }
            // Binary engines, secondary slots and multi-file rewrites need their own locator mappings.
            if (format is not (JsonFormat or DelimitedFormat or XmlFormat or YamlFormat or IniFormat or TomlFormat
                or StringsFormat or LuaFormat or LocalizationTextFormat or PoFormat or RenpyFormat
                or UnrealLocresFormat or GodotTranslationFormat or SourceKeyValuesFormat or CreationStringTableFormat)) continue;
            if (!files.TryGetValue(path, out var file) || file.Size > 128 * 1024 * 1024) continue;
            Dictionary<string, TextSlot> slots;
            try
            {
                var bytes = file.Read(token);
                var decoded = format is DelimitedFormat table ? table.Extract(bytes, settings.GetExtractionRule(group.Key))
                    : format.Extract(bytes);
                slots = decoded.ToDictionary(slot => slot.Locator, StringComparer.Ordinal);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                unreadable = true;
                continue;
            }
            foreach (var unit in group)
            {
                token.ThrowIfCancellationRequested();
                string? value = slots.TryGetValue(unit.Locator, out var slot) ? slot.ExistingTarget ?? slot.Source : null;
                if (value?.Contains('\uFFFD') == true || value?.Contains('\0') == true) unreadable = true;
                if (value != unit.Target)
                {
                    report.FirstMismatchId ??= unit.Id;
                    if (!evidence.Transformed) mismatch = true;
                    continue;
                }
                report.Matched++;
                if (ArabicTextEngine.HasArabic(value) && value.Any(char.IsAsciiLetterOrDigit)) report.Mixed++;
            }
        }
        report.Encoding = unreadable ? OutputCheck.Failed : report.Matched == rows.Count ? OutputCheck.Passed
            : report.Matched > 0 ? OutputCheck.Review : OutputCheck.Untested;
        report.ApprovedIds = mismatch || unreadable ? OutputCheck.Failed : report.Matched == rows.Count
            ? OutputCheck.Passed : OutputCheck.Review;
        if (report.Mixed > 0) report.MixedDirection = OutputCheck.Review;
        else if (report.Matched == rows.Count && !unreadable) report.MixedDirection = OutputCheck.Passed;
    }

    private void InspectOutputDeployment(InstallManifest install, OutputVerification report, CancellationToken token)
    {
        if (install.Changes.Count == 0) return;
        var state = PackageInstaller.InspectInPlaceStatus(store, token);
        if (state.Health is InPlaceInstallHealth.DifferentDestination or InPlaceInstallHealth.RecoveryRequired
            or InPlaceInstallHealth.ModifiedExternally)
        {
            report.Conflicts = OutputCheck.Failed;
            report.Rollback = OutputCheck.Review;
            return;
        }
        string destination = PackageInstaller.ResolveInstallDestination(store);
        if (state.Health == InPlaceInstallHealth.Absent)
        {
            bool orphan = PackageInstaller.FindProjectPatches(settings, state, destination, token).Count > 0;
            report.Conflicts = orphan || !CheckHashes(destination, original: true) ? OutputCheck.Failed : OutputCheck.Passed;
            return;
        }

        var receipt = JsonSerializer.Deserialize<InstallReceipt>(ReadMetadata(state.ReceiptDirectory, "receipt.json"));
        if (receipt == null || !receipt.Changes.OrderBy(c => c.Path, StringComparer.Ordinal)
            .SequenceEqual(install.Changes.OrderBy(c => c.Path, StringComparer.Ordinal)))
        {
            report.Conflicts = OutputCheck.Review;
            return;
        }
        if (state.Health == InPlaceInstallHealth.VerifiedRestored)
        {
            report.Restoration = CheckHashes(destination, original: true) ? OutputCheck.Passed : OutputCheck.Failed;
            report.Conflicts = report.Restoration;
            return;
        }
        report.Installation = CheckHashes(destination, original: false) ? OutputCheck.Passed : OutputCheck.Failed;
        report.Rollback = CheckHashes(Path.Combine(state.ReceiptDirectory, "original"), original: true)
            ? OutputCheck.Passed : OutputCheck.Failed;
        report.Conflicts = report.Installation == OutputCheck.Passed && report.Rollback == OutputCheck.Passed
            ? OutputCheck.Passed : OutputCheck.Failed;

        bool CheckHashes(string root, bool original)
        {
            foreach (var item in install.Changes)
            {
                token.ThrowIfCancellationRequested();
                string file = CheckedFile(root, item.Path);
                string expected = original ? item.OriginalHash : item.LocalizedHash;
                if (expected.Length == 0 ? Path.Exists(file)
                    : !File.Exists(file) || PackageInstaller.FileHash(file, token) != expected) return false;
            }
            return true;
        }
    }
}
