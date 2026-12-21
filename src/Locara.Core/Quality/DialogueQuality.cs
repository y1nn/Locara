using System.Text.RegularExpressions;

namespace Locara.Core;

public enum DialogueIssueKind
{
    BlankTranslation, BlankLines, MissingSpeaker, SpeakerOrder, Placeholder, RichText,
    PossibleOmission, PossibleMisplacement, DuplicateTarget, Length, Untranslated,
    Glossary, MixedDirection, Punctuation, Layout
}

public sealed record DialogueIssue(DialogueIssueKind Kind, bool BlocksReview, string Evidence = "");

public sealed record DialogueReviewItem(
    Unit Unit, IReadOnlyList<DialogueIssue> Issues, string? ProposedTarget)
{
    public bool HasStructuralIssue => Issues.Any(issue => issue.BlocksReview);
}

public static partial class DialogueQuality
{
    public const int PreviewWidth = 45;

    [GeneratedRegex(@"^(?<name>[\p{L}][\p{L}\p{M}\d_'-]*(?:[ \t]+[\p{L}][\p{L}\p{M}\d_'-]*){0,2})[ \t]*[:：][ \t]*\S",
        RegexOptions.CultureInvariant)]
    private static partial Regex SpeakerPrefix();

    [GeneratedRegex(@"\p{L}[\p{L}\p{M}\p{Nd}]*", RegexOptions.CultureInvariant)]
    private static partial Regex Words();

    [GeneratedRegex(@"[a-z]{2,}(?:[ \t]+[a-z]{2,})+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LatinPhrase();

    private sealed record Comparison(Unit Unit, string SourceKey, string TargetKey, bool InScope);

    public static IReadOnlyList<DialogueReviewItem> Examine(
        IReadOnlyList<Unit> units, IReadOnlyDictionary<string, string>? glossary = null,
        string engine = "", CancellationToken cancellation = default) =>
        Examine(units, glossary, GlossaryConsistencyChecker.Compile(glossary), engine, cancellation);

    private static IReadOnlyList<DialogueReviewItem> Examine(
        IReadOnlyList<Unit> units, IReadOnlyDictionary<string, string>? glossary, CompiledGlossary compiled,
        string engine, CancellationToken cancellation)
    {
        var rows = new List<Comparison>(units.Count);
        foreach (var unit in units)
        {
            cancellation.ThrowIfCancellationRequested();
            string source = UiLengthGuard.CleanVisibleText(unit.Source, engine);
            if (!source.Any(char.IsLetter)) continue;
            bool dialogue = ContentCategoryClassifier.ClassifyUnit(unit, engine) == ContentCategory.DialogueAndSubtitles;
            string sourceKey = WordKey(source);
            string targetKey = WordKey(UiLengthGuard.CleanVisibleText(unit.Target, engine));
            rows.Add(new(unit, sourceKey, targetKey, dialogue));
        }

        // Only substantial repeated text is compared. Brief replies frequently have legitimate identical translations.
        var groups = rows.Where(row => IsSubstantial(row.TargetKey))
            .ToLookup(row => row.TargetKey, StringComparer.Ordinal);
        var sourceGroups = rows.Where(row => IsSubstantial(row.SourceKey))
            .ToLookup(row => row.SourceKey, StringComparer.Ordinal);
        var anchors = groups.ToDictionary(group => group.Key, group => group
            .OrderBy(row => row.Unit.Status == "approved" ? 0 : 1)
            .DistinctBy(row => row.SourceKey).Take(12).ToArray(), StringComparer.Ordinal);
        var result = new List<DialogueReviewItem>();
        foreach (var row in rows.Where(row => row.InScope && row.Unit.Status != "skipped"))
        {
            cancellation.ThrowIfCancellationRequested();
            // Pending untranslated work remains in the translation queue.
            if (row.Unit.Status == "pending" && string.IsNullOrWhiteSpace(row.Unit.Target)) continue;
            var issues = Inspect(row.Unit, glossary, compiled, engine);
            if (anchors.TryGetValue(row.TargetKey, out var peers))
            {
                var other = peers.FirstOrDefault(peer => Unrelated(row.SourceKey, peer.SourceKey));
                if (other != null)
                {
                    issues.Add(new(DialogueIssueKind.DuplicateTarget, false, other.Unit.Source));
                    if (row.Unit.Status != "approved" && other.Unit.Status == "approved")
                        issues.Add(new(DialogueIssueKind.PossibleMisplacement, false, other.Unit.Source));
                }
            }

            if (row.SourceKey != row.TargetKey && !issues.Any(issue => issue.Kind == DialogueIssueKind.PossibleMisplacement))
            {
                var copied = sourceGroups[row.TargetKey].FirstOrDefault(other => Unrelated(row.SourceKey, other.SourceKey));
                if (copied != null)
                    issues.Add(new(DialogueIssueKind.PossibleMisplacement, false, copied.Unit.Source));
            }

            if (issues.Count == 0) continue;
            var proposal = issues.Count == 1 && issues[0].Kind == DialogueIssueKind.BlankLines
                ? ProposeSpacing(row.Unit, engine) : null;
            result.Add(new(row.Unit, issues.ToArray(), proposal));
        }
        return result;
    }

    private static string WordKey(string text) =>
        string.Join(' ', Words().Matches(text).Select(match => match.Value.ToUpperInvariant()));

    private static bool IsSubstantial(string key) => key.Length >= 18 && key.Count(c => c == ' ') >= 2;

    private static bool Unrelated(string left, string right)
    {
        if (left == right) return false;
        var leftWords = left.Split(' ').ToHashSet(StringComparer.Ordinal);
        var rightWords = right.Split(' ').ToHashSet(StringComparer.Ordinal);
        int shared = leftWords.Count(rightWords.Contains);
        return 2L * shared < Math.Min(leftWords.Count, rightWords.Count);
    }

    private static List<DialogueIssue> Inspect(Unit row, IReadOnlyDictionary<string, string>? glossary,
        CompiledGlossary compiled, string engine)
    {
        var issues = new List<DialogueIssue>();
        if (string.IsNullOrWhiteSpace(row.Target))
        {
            issues.Add(new(DialogueIssueKind.BlankTranslation, true));
            return issues;
        }

        var sourceTokens = Tokens.Find(row.Source, engine);
        var targetTokens = Tokens.Find(row.Target, engine);
        if (!sourceTokens.Where(token => !token.StartsWith('<')).SequenceEqual(targetTokens.Where(token => !token.StartsWith('<'))))
            issues.Add(new(DialogueIssueKind.Placeholder, true));
        if (!sourceTokens.Where(token => token.StartsWith('<')).SequenceEqual(targetTokens.Where(token => token.StartsWith('<')))
            || !Tokens.ValidTagNesting(row.Source, row.Target)
            || ((row.Source.Contains("</>", StringComparison.Ordinal) || row.Target.Contains("</>", StringComparison.Ordinal))
                && !Tokens.SameRichTags(row.Source, row.Target)))
            issues.Add(new(DialogueIssueKind.RichText, true));

        var sourceLines = SplitLines(row.Source);
        var targetLines = SplitLines(row.Target);
        if (BlankLinesChanged(sourceLines, targetLines))
            issues.Add(new(DialogueIssueKind.BlankLines, true));

        CheckSpeakers(sourceLines, targetLines, glossary, issues);
        string source = UiLengthGuard.CleanVisibleText(row.Source, engine);
        string target = UiLengthGuard.CleanVisibleText(row.Target, engine);
        if (target.Length > 0 && string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
            issues.Add(new(DialogueIssueKind.Untranslated, false));

        int visibleSource = UiLengthGuard.CountVisibleGlyphChars(source);
        int visibleTarget = UiLengthGuard.CountVisibleGlyphChars(target);
        bool omission = (visibleSource >= 36 && visibleTarget * 4L < visibleSource)
            || (ContentLines(sourceLines) >= 3 && ContentLines(targetLines) * 2L <= ContentLines(sourceLines))
            || WorkflowReview.DetailsChanged(Tokens.ReplaceTokens(row.Source, _ => " ", engine),
                Tokens.ReplaceTokens(row.Target, _ => " ", engine));
        if (omission) issues.Add(new(DialogueIssueKind.PossibleOmission, false));
        if ((visibleSource >= 36 && visibleTarget * 4L < visibleSource) || visibleTarget > Math.Max(75, visibleSource * 3L))
            issues.Add(new(DialogueIssueKind.Length, false));

        var vocabulary = GlossaryConsistencyChecker.CheckUnit(row.Source, row.Target, compiled, engine);
        if (vocabulary.Count > 0)
            issues.Add(new(DialogueIssueKind.Glossary, false,
                string.Join(" · ", vocabulary.Select(term => $"{term.TermSource} → {term.ExpectedArabic}"))));
        if ((ArabicTextEngine.HasArabic(target) && LatinPhrase().IsMatch(target))
            || !BidiControls(row.Source).SequenceEqual(BidiControls(row.Target)))
            issues.Add(new(DialogueIssueKind.MixedDirection, false));

        if (TerminalCue(source) != TerminalCue(target))
            issues.Add(new(DialogueIssueKind.Punctuation, false));

        int maxSourceLine = MaxVisibleLine(sourceLines, engine), maxTargetLine = MaxVisibleLine(targetLines, engine);
        if (maxTargetLine > PreviewWidth &&
            (maxSourceLine <= PreviewWidth || maxTargetLine * 2L > maxSourceLine * 3L))
            issues.Add(new(DialogueIssueKind.Layout, false));
        return issues;
    }

    private static IEnumerable<char> BidiControls(string text) =>
        text.Where(c => c is >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069');

    private static char TerminalCue(string text)
    {
        string trimmed = text.TrimEnd(' ', '"', '\'', '»', '”', '’', ')', ']');
        if (trimmed.EndsWith("...", StringComparison.Ordinal) || trimmed.EndsWith('…')) return '…';
        if (trimmed.EndsWith('?') || trimmed.EndsWith('؟')) return '?';
        if (trimmed.EndsWith('!') || trimmed.EndsWith('！')) return '!';
        return '\0';
    }

    private static int MaxVisibleLine(string[] lines, string engine) => lines
        .Max(line => UiLengthGuard.CountVisibleGlyphChars(UiLengthGuard.CleanVisibleText(line, engine)));

    private static string[] SplitLines(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');

    private static int ContentLines(string[] lines) => lines.Count(line => !string.IsNullOrWhiteSpace(line));

    private static int[] BlankRuns(string[] lines)
    {
        var gaps = new List<int>();
        int blank = 0;
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line)) blank++;
            else
            {
                gaps.Add(blank);
                blank = 0;
            }
        }
        gaps.Add(blank);
        return gaps.ToArray();
    }

    private static bool BlankLinesChanged(string[] source, string[] target)
    {
        var expected = BlankRuns(source);
        var actual = BlankRuns(target);
        // Where paragraphs naturally reflow, compare gap runs and edge spacing rather than line positions.
        return expected.Length == actual.Length
            ? !expected.SequenceEqual(actual)
            : expected[0] != actual[0] || expected[^1] != actual[^1]
                || !expected.Skip(1).SkipLast(1).Where(count => count > 0)
                    .SequenceEqual(actual.Skip(1).SkipLast(1).Where(count => count > 0));
    }

    internal static string? ProposeSpacing(Unit unit, string engine)
    {
        if (unit.Status is not ("translated" or "imported") || unit.Warning.Length > 0
            || string.IsNullOrWhiteSpace(unit.Target))
            return null;
        var source = SplitLines(unit.Source);
        var target = SplitLines(unit.Target);
        var content = new Queue<string>(target.Where(line => !string.IsNullOrWhiteSpace(line)));
        if (content.Count != ContentLines(source) || !BlankLinesChanged(source, target)) return null;

        string newline = unit.Target.Contains("\r\n", StringComparison.Ordinal) ? "\r\n"
            : unit.Target.Contains('\n') ? "\n"
            : unit.Target.Contains('\r') ? "\r"
            : unit.Source.Contains("\r\n", StringComparison.Ordinal) ? "\r\n"
            : unit.Source.Contains('\r') && !unit.Source.Contains('\n') ? "\r" : "\n";
        // Mixed delimiters can carry format-specific meaning. Keep this as a manual review.
        string rest = unit.Target.Replace(newline, "", StringComparison.Ordinal);
        if (rest.Contains('\r') || rest.Contains('\n')) return null;
        string proposed = string.Join(newline, source.Select(line =>
            string.IsNullOrWhiteSpace(line) ? "" : content.Dequeue()));
        return Tokens.Validate(unit.Source, proposed, engine).Length == 0 ? proposed : null;
    }

    private static void CheckSpeakers(string[] source, string[] target, IReadOnlyDictionary<string, string>? glossary,
        List<DialogueIssue> issues)
    {
        var expected = source.Select(line => line.TrimStart()).Select(line =>
                GameTermMiner.TryExtractSpeaker(line, null, out var speaker) ? speaker : "")
            .Where(speaker => speaker.Length > 0).ToArray();
        if (expected.Length == 0) return;
        var actual = target.Select(line => SpeakerPrefix().Match(line.TrimStart()))
            .Where(match => match.Success).Select(match => match.Groups["name"].Value).ToArray();
        if (actual.Length < expected.Length)
        {
            issues.Add(new(DialogueIssueKind.MissingSpeaker, true, string.Join(" · ", expected)));
            return;
        }

        if (actual.Length != expected.Length) return;
        var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string speaker in expected.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            // An ambiguous alias cannot establish that the order changed.
            AddAlias(speaker, speaker);
            if (glossary?.TryGetValue(speaker, out var translated) == true)
                AddAlias(translated.Trim(), speaker);
        }

        string[] recognized = actual.Select(name => aliases.GetValueOrDefault(name) ?? "").ToArray();
        if (recognized.All(speaker => speaker.Length > 0)
            && !expected.SequenceEqual(recognized, StringComparer.OrdinalIgnoreCase))
            issues.Add(new(DialogueIssueKind.SpeakerOrder, true, string.Join(" · ", expected)));

        void AddAlias(string alias, string speaker)
        {
            if (!aliases.TryAdd(alias, speaker) && !string.Equals(aliases[alias], speaker, StringComparison.OrdinalIgnoreCase))
                aliases[alias] = "";
        }
    }
}
