namespace Locara.Core;

public sealed class DialogueReviewSession
{
    private sealed record Scope(string Path, string Source, string SourceScope, string ScanVersion, string Package, string Engine)
    {
        internal static Scope Read(ProjectStore project)
        {
            var settings = new ProjectSettings(project);
            return new(project.DirectoryPath, settings.Source, settings.SourceScope, settings.ScanVersion,
                settings.ScannedPackage, settings.ScannedEngine);
        }
    }

    private sealed record Proposal(string Id, string Source, string Target, string Status, string Warning, long Revision,
        string ProposedTarget)
    {
        internal bool CanApply(Unit? unit) => unit != null && unit.Revision == Revision && unit.Source == Source
            && unit.Target == Target && unit.Status == Status && unit.Warning == Warning
            && unit.Status is "translated" or "imported";

        internal bool CanUndo(Unit? unit) => unit != null && unit.Revision == Revision + 1 && unit.Source == Source
            && unit.Target == ProposedTarget && unit.Status == "translated" && unit.Warning.Length == 0;
    }

    private readonly Scope scope;
    private readonly Dictionary<string, Proposal> proposals;
    private readonly Stack<Proposal[]> history = new();
    public IReadOnlyList<DialogueReviewItem> Items { get; }
    public string Engine => scope.Engine;
    public bool CanUndo => history.Count > 0;

    private DialogueReviewSession(Scope scope, IReadOnlyList<DialogueReviewItem> items)
    {
        this.scope = scope;
        Items = items;
        // Hold immutable expected revisions and text separately from the mutable UI Unit instances.
        proposals = items.Where(item => item.ProposedTarget != null).ToDictionary(
            item => item.Unit.Id, item => new Proposal(item.Unit.Id, item.Unit.Source, item.Unit.Target,
                item.Unit.Status, item.Unit.Warning, item.Unit.Revision, item.ProposedTarget!), StringComparer.Ordinal);
    }

    public static DialogueReviewSession Read(ProjectStore project, CancellationToken cancellation = default)
    {
        project.Execute("BEGIN");
        try
        {
            var scope = Scope.Read(project);
            var units = project.Units(limit: -1);
            var glossary = project.Glossary();
            var items = DialogueQuality.Examine(units, glossary, scope.Engine, cancellation);
            var session = new DialogueReviewSession(scope, items);
            project.Execute("COMMIT");
            return session;
        }
        catch
        {
            project.Execute("ROLLBACK");
            throw;
        }
    }

    /// <summary>Apply explicitly selected spacing proposals as drafts. Stale and protected rows are skipped.</summary>
    public DialogueReviewEditResult Accept(ProjectStore project, IEnumerable<string> selected)
    {
        var ids = selected.Distinct(StringComparer.Ordinal).ToArray();
        var applied = new List<Proposal>(ids.Length);
        project.Execute("BEGIN IMMEDIATE");
        try
        {
            if (Scope.Read(project) == scope)
            {
                foreach (string id in ids)
                {
                    if (!proposals.TryGetValue(id, out var proposal)) continue;
                    var current = project.UnitsById(id);
                    if (current == null || !proposal.CanApply(current)
                        || DialogueQuality.ProposeSpacing(current, scope.Engine) != proposal.ProposedTarget)
                        continue;
                    current.Target = proposal.ProposedTarget;
                    project.Save(current, approve: false, pendingOnly: false, engine: scope.Engine);
                    applied.Add(proposal);
                }
            }
            project.Execute("COMMIT");
        }
        catch
        {
            project.Execute("ROLLBACK");
            throw;
        }
        if (applied.Count > 0) history.Push(applied.ToArray());
        var changed = applied.Select(proposal => proposal.Id).ToArray();
        return new(changed, ids.Except(changed, StringComparer.Ordinal).ToArray());
    }

    /// <summary>Restore exactly the preceding draft state when the accepted revision is still current.</summary>
    public DialogueReviewEditResult Undo(ProjectStore project)
    {
        if (!history.TryPeek(out var batch)) return new([], []);

        var restored = new List<string>(batch.Length);
        project.Execute("BEGIN IMMEDIATE");
        try
        {
            if (Scope.Read(project) == scope)
            {
                foreach (var proposal in batch)
                {
                    if (!proposal.CanUndo(project.UnitsById(proposal.Id))) continue;
                    project.Execute("""
                        UPDATE units SET target=$t,status=$s,warning=$w,revision=revision+1
                        WHERE id=$i AND revision=$r AND active=1 AND status='translated'
                        """, ("$t", proposal.Target), ("$s", proposal.Status), ("$w", proposal.Warning),
                        ("$i", proposal.Id), ("$r", proposal.Revision + 1));
                    restored.Add(proposal.Id);
                }
            }
            project.Execute("COMMIT");
        }
        catch
        {
            project.Execute("ROLLBACK");
            throw;
        }

        history.Pop();
        return new(restored, batch.Select(proposal => proposal.Id).Except(restored, StringComparer.Ordinal).ToArray());
    }
}

public sealed record DialogueReviewEditResult(IReadOnlyList<string> ChangedIds, IReadOnlyList<string> SkippedIds)
{
    public int Skipped => SkippedIds.Count;
}
