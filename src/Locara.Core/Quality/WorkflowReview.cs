using System.Text.RegularExpressions;

namespace Locara.Core;

[Flags]
public enum ReviewReason
{
    None = 0, Format = 1, Untranslated = 2, Glossary = 4, Length = 8, Reviewer = 16,
    DifferentSources = 32, Context = 64, AddedDetails = 128,
    DialogueStructure = 256, DialogueMeaning = 512
}

/// <summary>Advisory triage. The existing QA gate remains authoritative for build eligibility.</summary>
public sealed partial record WorkflowReview(PreBuildQaReport Quality, IReadOnlyDictionary<string, ReviewReason> Reasons)
{
    [GeneratedRegex(@"https?://[^\s]+|(?:(?<![\p{L}\p{N}])[+\-−])?\p{Nd}+(?:[.٫]\p{Nd}+)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Detail();

    internal static bool DetailsChanged(string source, string target)
    {
        static IEnumerable<string> Values(string text) => Detail().Matches(text)
            .Select(m => string.Concat(m.Value.Select(c => char.IsDigit(c) ? (char)('0' + char.GetNumericValue(c))
                : c switch { '−' => '-', '٫' => '.', _ => c })))
            .Order(StringComparer.Ordinal);

        return !Values(source).SequenceEqual(Values(target), StringComparer.Ordinal);
    }

    public static WorkflowReview Read(ProjectStore project, CancellationToken cancellation = default)
    {
        var units = project.Units(limit: -1);
        cancellation.ThrowIfCancellationRequested();
        var qa = PreBuildQaGate.Evaluate(project, units);
        var reasons = new Dictionary<string, ReviewReason>(StringComparer.Ordinal);
        void Flag(string id, ReviewReason reason) => reasons[id] = reasons.GetValueOrDefault(id) | reason;
        foreach (var id in qa.TokenErrors.UnitIds) Flag(id, ReviewReason.Format);
        foreach (var id in qa.GlossaryViolations.UnitIds) Flag(id, ReviewReason.Glossary);
        foreach (var id in qa.LengthWarnings.UnitIds) Flag(id, ReviewReason.Length);

        var team = new TranslationTeam(project);
        var settings = new ProjectSettings(project);
        var notes = settings.ScannedSource == project.Info.Source && team.Latest is { } plan
            && plan.Package == settings.ScannedPackage && plan.Engine == settings.ScannedEngine
            ? team.ReadFlaggedNoteUnitIds(plan) : new HashSet<string>(StringComparer.Ordinal);
        var byTarget = new Dictionary<string, Unit>(StringComparer.Ordinal);
        var bySource = new Dictionary<string, Unit>(StringComparer.Ordinal);
        foreach (var row in units)
        {
            cancellation.ThrowIfCancellationRequested();
            if (notes.Contains(row.Id)) Flag(row.Id, ReviewReason.Reviewer);
            string source = row.Source.Trim(), target = row.Target.Trim();
            // Pending work belongs to translation, unless a previous attempt left a note.
            if (target.Length == 0)
            {
                if (row.Status != "pending") Flag(row.Id, ReviewReason.Untranslated);
                continue;
            }
            if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase) && source.Any(char.IsLetter))
                Flag(row.Id, ReviewReason.Untranslated);
            if (byTarget.TryGetValue(target, out var sameTarget) && sameTarget.Source.Trim() != source)
            {
                Flag(row.Id, ReviewReason.DifferentSources);
                Flag(sameTarget.Id, ReviewReason.DifferentSources);
            }
            else byTarget.TryAdd(target, row);
            if (bySource.TryGetValue(source, out var sameSource) && sameSource.Target.Trim() != target)
            {
                Flag(row.Id, ReviewReason.Context);
                Flag(sameSource.Id, ReviewReason.Context);
            }
            else bySource.TryAdd(source, row);
            if (target.Length > Math.Max(100, source.Length * 4L) ||
                DetailsChanged(source, target))
                Flag(row.Id, ReviewReason.AddedDetails);
        }
        // Propagate collisions to every occurrence, even if the first two were identical.
        foreach (var row in units)
        {
            cancellation.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(row.Target)) continue;
            var targetGroup = reasons.GetValueOrDefault(byTarget[row.Target.Trim()].Id);
            var sourceGroup = reasons.GetValueOrDefault(bySource[row.Source.Trim()].Id);
            if ((targetGroup & ReviewReason.DifferentSources) != 0) Flag(row.Id, ReviewReason.DifferentSources);
            if ((sourceGroup & ReviewReason.Context) != 0) Flag(row.Id, ReviewReason.Context);
        }
        foreach (var item in DialogueQuality.Examine(units, project.Glossary(), settings.ScannedEngine, cancellation))
        {
            if (item.HasStructuralIssue) Flag(item.Unit.Id, ReviewReason.DialogueStructure);
            if (item.Issues.Any(issue => !issue.BlocksReview)) Flag(item.Unit.Id, ReviewReason.DialogueMeaning);
        }
        return new(qa, reasons);
    }
}
