using System.Text;
using System.Text.Json;

namespace Locara.Core;

public sealed record ArabicInspectionPage(IReadOnlyList<Unit> Rows, bool HasNext);

public sealed record ArabicRepairHistoryEntry(Guid Id, string UnitId, string Location, DateTimeOffset SavedAt,
    DateTimeOffset? UndoneAt, ArabicRepairKind Kind, ArabicInspectionMetrics Before, ArabicInspectionMetrics After);

public sealed record ArabicRepairComparison(string Before, string After, bool CanUndo);

public sealed class ArabicInspectionProject
{
    internal const string HistoryKey = "arabic-inspection-history-v1";
    public const int HistoryLimit = 64;
    public const int PageSize = 60;
    private const int MaxHistorySize = 256 * 1024;

    private sealed record Scope(string Project, string Source, string SourceScope, string Package, string Scan, string Engine)
    {
        public string Key => Identity.Hash(JsonSerializer.SerializeToUtf8Bytes(new[] { SourceScope, Package }));
        public static Scope Read(ProjectStore project)
        {
            var settings = new ProjectSettings(project);
            return new(project.DirectoryPath, settings.Source, settings.SourceScope, settings.ScannedPackage,
                settings.Source == settings.ScannedSource ? settings.ScanVersion : "", settings.ScannedEngine);
        }
    }

    private sealed record HistoryItem(Guid Id, string Scope, string Scan, string UnitId, DateTimeOffset SavedAt,
        DateTimeOffset? UndoneAt, long Revision, string OldStatus, string SourceFingerprint, string BeforeFingerprint,
        string AfterFingerprint, ArabicRepairKind Kind, ArabicInspectionMetrics Before, ArabicInspectionMetrics After,
        ArabicInspection.InverseEdit[] Edits);

    private readonly Scope scope;
    private readonly string scopeKey;
    public string Engine => scope.Engine;
    public bool CanInspect => scope.SourceScope.Length > 0 && scope.Scan.Length > 0;

    private ArabicInspectionProject(Scope scope)
    {
        this.scope = scope;
        scopeKey = scope.Key;
    }

    public static ArabicInspectionProject Open(ProjectStore project) =>
        Transact(project, write: false, () => new ArabicInspectionProject(Scope.Read(project)));

    public ArabicInspectionPage ReadPage(ProjectStore project, string search, int offset)
    {
        return Transact(project, write: false, () =>
        {
            if (!Matches(project)) return new ArabicInspectionPage([], false);
            var rows = project.Units(search.Trim(), Math.Max(0, offset), PageSize + 1);
            return new ArabicInspectionPage(rows.Take(PageSize).ToArray(), rows.Count > PageSize);
        });
    }

    public Unit? ReadUnit(ProjectStore project, string id) => Transact(project, write: false, () =>
        Matches(project) ? project.UnitsById(id) : null);

    public IReadOnlyList<ArabicRepairHistoryEntry> ReadHistory(ProjectStore project) =>
        Transact<IReadOnlyList<ArabicRepairHistoryEntry>>(project, write: false, () =>
        {
            if (!Matches(project)) return [];
            var entries = ReadStored(project).Where(entry => entry.Scope == scopeKey).ToArray();
            var active = project.UnitsByExactIds(entries.Select(entry => entry.UnitId).Distinct(StringComparer.Ordinal).ToArray())
                .ToDictionary(unit => unit.Id, unit => unit.Locator, StringComparer.Ordinal);
            return entries.Select(entry => new ArabicRepairHistoryEntry(
                entry.Id, entry.UnitId, active.GetValueOrDefault(entry.UnitId, ""), entry.SavedAt, entry.UndoneAt,
                entry.Kind, entry.Before, entry.After)).ToArray();
        });

    public bool Apply(ProjectStore project, Unit expected, ArabicRepairProposal proposal) =>
        Transact(project, write: true, () =>
        {
            if (!Matches(project)) return false;
            var current = project.UnitsById(expected.Id);
            if (current == null || current.Revision >= long.MaxValue - 1 || current.Revision != expected.Revision || current.Status != expected.Status ||
                current.Warning != expected.Warning || current.Source != expected.Source || current.Target != expected.Target ||
                ArabicInspection.MakeRepair(current, Engine) is not { } allowed || allowed.Proposal != proposal)
                return false;

            var history = ReadStored(project);
            var entry = new HistoryItem(Guid.NewGuid(), scopeKey, scope.Scan, current.Id, DateTimeOffset.UtcNow,
                null, current.Revision + 1, current.Status, Fingerprint(current.Source), Fingerprint(current.Target),
                Fingerprint(proposal.Target), proposal.Kind, ArabicInspection.Measure(current.Target, Engine),
                ArabicInspection.Measure(proposal.Target, Engine), allowed.Edits);

            current.Target = proposal.Target;
            project.Save(current, approve: false, pendingOnly: false, engine: Engine);
            history.Insert(0, entry);
            SaveHistory(project, history);
            return true;
        });

    public ArabicRepairComparison? Compare(ProjectStore project, Guid entryId) =>
        Transact(project, write: false, () =>
        {
            if (!Matches(project) || FindHistory(project, entryId) is not { } entry) return null;
            return CompareCurrent(project.UnitsById(entry.UnitId), entry);
        });

    public bool Undo(ProjectStore project, Guid entryId) =>
        Transact(project, write: true, () =>
        {
            if (!Matches(project)) return false;
            var history = ReadStored(project);
            int index = history.FindIndex(entry => entry.Id == entryId && entry.Scope == scopeKey);
            if (index < 0) return false;
            var entry = history[index];
            var current = project.UnitsById(entry.UnitId);
            if (CompareCurrent(current, entry) is not { CanUndo: true } comparison || current == null) return false;

            project.Execute("""
                UPDATE units SET target=$target,status=$status,revision=revision+1
                WHERE id=$id AND revision=$revision AND active=1 AND status='translated' AND warning=''
                """, ("$target", comparison.Before), ("$status", entry.OldStatus),
                ("$id", current.Id), ("$revision", current.Revision));
            history[index] = entry with { UndoneAt = DateTimeOffset.UtcNow };
            SaveHistory(project, history);
            return true;
        });

    private bool Matches(ProjectStore project) => CanInspect && Scope.Read(project) == scope;

    private ArabicRepairComparison? CompareCurrent(Unit? current, HistoryItem entry)
    {
        if (entry.Scan != scope.Scan || current == null || current.Warning.Length != 0 ||
            current.Target.Length > ArabicInspection.MaxTextLength || current.Source.Length > ArabicInspection.MaxTextLength ||
            Fingerprint(current.Source) != entry.SourceFingerprint)
            return null;

        if (entry.UndoneAt == null && current.Status == "translated" &&
            current.Revision == entry.Revision && current.Revision < long.MaxValue && Fingerprint(current.Target) == entry.AfterFingerprint &&
            ArabicInspection.Restore(current.Target, entry.Edits) is { } before && Fingerprint(before) == entry.BeforeFingerprint &&
            ArabicInspection.ProposeRepair(AsOriginalDraft(current, before, entry.OldStatus), Engine) == new ArabicRepairProposal(current.Target, entry.Kind))
            return new(before, current.Target, true);

        if (entry.UndoneAt != null && current.Status == entry.OldStatus &&
            current.Revision == entry.Revision + 1 && Fingerprint(current.Target) == entry.BeforeFingerprint &&
            ArabicInspection.ProposeRepair(current, Engine) is { } after && after.Kind == entry.Kind &&
            Fingerprint(after.Target) == entry.AfterFingerprint)
            return new(current.Target, after.Target, false);

        return null;
    }

    private static Unit AsOriginalDraft(Unit current, string target, string status) =>
        new() { Source = current.Source, Target = target, Status = status, Revision = current.Revision - 1 };

    private HistoryItem? FindHistory(ProjectStore project, Guid id) =>
        ReadStored(project).FirstOrDefault(entry => entry.Id == id && entry.Scope == scopeKey);

    private static string Fingerprint(string text) => Identity.Hash(Encoding.UTF8.GetBytes(text));

    private static List<HistoryItem> ReadStored(ProjectStore project)
    {
        string raw = project.Get(HistoryKey);
        if (raw.Length == 0 || raw.Length > MaxHistorySize) return [];
        try
        {
            return (JsonSerializer.Deserialize<HistoryItem[]>(raw) ?? [])
                .Where(entry => entry is { UnitId.Length: > 0 and <= 128, Scope.Length: 64, Scan.Length: > 0 and <= 128,
                    Revision: > 0 and < long.MaxValue, OldStatus: "translated" or "imported", Before: not null, After: not null,
                    Edits.Length: > 0 and <= ArabicInspection.MaxEdits } &&
                    entry.Edits.All(edit => edit != null))
                .Take(HistoryLimit).ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static void SaveHistory(ProjectStore project, List<HistoryItem> history)
    {
        string raw = JsonSerializer.Serialize(history.Take(HistoryLimit));
        project.Set(HistoryKey, raw);
    }

    private static T Transact<T>(ProjectStore project, bool write, Func<T> operation)
    {
        project.Execute(write ? "BEGIN IMMEDIATE" : "BEGIN");
        try
        {
            var result = operation();
            project.Execute("COMMIT");
            return result;
        }
        catch
        {
            project.Execute("ROLLBACK");
            throw;
        }
    }
}
