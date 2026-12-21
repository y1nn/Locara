using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Locara.Core;

[Flags]
public enum ArabicInspectionFinding
{
    None = 0,
    Empty = 1,
    LargeText = 2,
    MixedScript = 4,
    DirectionControls = 8,
    PresentationForms = 16,
    ProtectedTokens = 32,
    UnwrappedOverflow = 64,
    WrappedOverflow = 128,
    UiLength = 256,
    NoArabic = 512
}

[Flags]
public enum ArabicRepairKind { None = 0, QuestionMark = 1, RepeatedSpaces = 2 }

public sealed record ArabicInspectionMetrics(int LineCount, int LongestLine, int VisibleCharacters, int RawCharacters);

public sealed record ArabicInspectionReport(ArabicPreviewResult Preview, ArabicInspectionMetrics Original,
    ArabicInspectionFinding Findings, IReadOnlyList<int> SampleCodePoints);

public sealed record ArabicRepairProposal(string Target, ArabicRepairKind Kind);

public static partial class ArabicInspection
{
    internal const int MaxTextLength = 8192;
    internal const int MaxEdits = 32;
    internal const int MaxSpaceRun = 8;
    public const int HistoryWidth = 45;

    [GeneratedRegex(@"[\u0620-\u063f\u0641-\u064a][\u064b-\u065f]*\?\z", RegexOptions.CultureInvariant)]
    private static partial Regex TerminalQuestion();

    [GeneratedRegex(@"(?<=[\u0620-\u063f\u0641-\u064a\u064b-\u065f]) {2,}(?=[\u0620-\u063f\u0641-\u064a])",
        RegexOptions.CultureInvariant)]
    private static partial Regex RepeatedSpace();

    public static ArabicInspectionReport Inspect(Unit unit, int width, ArabicPreviewMode mode, string engine = "")
    {
        if (unit.Target.Length > MaxTextLength || unit.Source.Length > MaxTextLength)
            return new(ArabicPreviewFormatter.Format("", width, mode, engine), new(0, 0, 0, 0),
                ArabicInspectionFinding.LargeText, []);

        var preview = ArabicPreviewFormatter.Format(unit.Target, width, mode, engine);
        var original = Measure(unit.Target, engine);
        // Keep unknown placeholder substitutions out of the selected font coverage test.
        string logical = UiLengthGuard.CleanVisibleText(unit.Target, engine);
        string visible = logical;
        if (mode == ArabicPreviewMode.PreShaped)
            visible = UiLengthGuard.CleanVisibleText(preview.RawEngineOutput, engine);
        var codePoints = visible.EnumerateRunes()
            .Where(rune => !Rune.IsWhiteSpace(rune) && Rune.GetUnicodeCategory(rune) != UnicodeCategory.Format)
            .Select(rune => rune.Value).Distinct().ToArray();
        ArabicInspectionFinding findings = ArabicInspectionFinding.None;
        if (string.IsNullOrWhiteSpace(unit.Target)) findings |= ArabicInspectionFinding.Empty;
        else if (!ArabicTextEngine.HasArabic(logical))
            findings |= ArabicInspectionFinding.NoArabic;
        else if (logical.Any(char.IsAsciiLetter))
            findings |= ArabicInspectionFinding.MixedScript;
        if (unit.Target.Any(IsDirectionControl)) findings |= ArabicInspectionFinding.DirectionControls;
        if (unit.Target.Any(c => c is >= '\uFB50' and <= '\uFDFF' or >= '\uFE70' and <= '\uFEFC'))
            findings |= ArabicInspectionFinding.PresentationForms;
        if (HasTokenIssue(unit.Source, unit.Target, engine)) findings |= ArabicInspectionFinding.ProtectedTokens;
        if (original.LongestLine > preview.BoxWidthChars) findings |= ArabicInspectionFinding.UnwrappedOverflow;
        if (preview.ExceedsBoxWidth) findings |= ArabicInspectionFinding.WrappedOverflow;
        if (UiLengthGuard.Evaluate(unit.Source, unit.Target, unit.Context, unit.Locator, engine)
            .Severity is UiLengthSeverity.Warning or UiLengthSeverity.Overflow)
            findings |= ArabicInspectionFinding.UiLength;
        return new(preview, original, findings, codePoints);
    }

    internal static ArabicInspectionMetrics Measure(string text, string engine)
    {
        if (text.Length == 0) return new(0, 0, 0, 0);
        string[] lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        var lengths = lines.Select(line => UiLengthGuard.CountVisibleGlyphChars(UiLengthGuard.CleanVisibleText(line, engine))).ToArray();
        return new(lines.Length, lengths.Max(), lengths.Sum(), text.Length);
    }

    private static bool IsDirectionControl(char c) =>
        c is '\u061c' or '\u200e' or '\u200f' or >= '\u202a' and <= '\u202e' or >= '\u2066' and <= '\u2069';

    private static bool HasTokenIssue(string source, string target, string engine) =>
        Tokens.Validate(source, target, engine).Length != 0 || !Tokens.SameRichTags(source, target);

    // Every edit has a fixed inverse. Recorded offsets refer to the repaired target.
    internal sealed record InverseEdit(int Offset, ArabicRepairKind Kind, int ExtraSpaces);

    internal sealed record Repair(ArabicRepairProposal Proposal, InverseEdit[] Edits);

    public static ArabicRepairProposal? ProposeRepair(Unit unit, string engine = "") => MakeRepair(unit, engine)?.Proposal;

    internal static Repair? MakeRepair(Unit unit, string engine)
    {
        if (unit.Status is not ("translated" or "imported") || unit.Warning.Length != 0 ||
            unit.Revision == long.MaxValue || unit.Source.Length > MaxTextLength || unit.Target.Length > MaxTextLength ||
            !ArabicTextEngine.HasArabic(unit.Target) || unit.Target.Any(IsDirectionControl) ||
            HasTokenIssue(unit.Source, unit.Target, engine))
            return null;

        var edits = new List<InverseEdit>();
        if (unit.Source.EndsWith('?') && TerminalQuestion().IsMatch(unit.Target))
            edits.Add(new(unit.Target.Length - 1, ArabicRepairKind.QuestionMark, 0));
        if (!unit.Source.Contains("  ", StringComparison.Ordinal))
            edits.AddRange(RepeatedSpace().Matches(unit.Target).Where(match => match.Length <= MaxSpaceRun)
                .Select(match => new InverseEdit(match.Index, ArabicRepairKind.RepeatedSpaces, match.Length - 1)));

        var tokens = Tokens.MatchTokens(unit.Target, engine);
        var ordered = edits.Where(edit => !tokens.Any(token =>
            edit.Offset < token.Index + token.Length && edit.Offset + edit.ExtraSpaces >= token.Index))
            .OrderBy(edit => edit.Offset).ToArray();
        if (ordered.Length == 0 || ordered.Length > MaxEdits) return null;

        var target = new StringBuilder(unit.Target);
        int removed = 0;
        for (int i = 0; i < ordered.Length; i++)
        {
            var edit = ordered[i] with { Offset = ordered[i].Offset - removed };
            ordered[i] = edit;
            if (edit.Kind == ArabicRepairKind.QuestionMark) target[edit.Offset] = '؟';
            else target.Remove(edit.Offset + 1, edit.ExtraSpaces);
            removed += edit.ExtraSpaces;
        }

        string repaired = target.ToString();
        if (HasTokenIssue(unit.Source, repaired, engine) ||
            !Tokens.Find(unit.Target, engine).SequenceEqual(Tokens.Find(repaired, engine)))
            return null;

        var kind = ordered.Aggregate(ArabicRepairKind.None, (all, edit) => all | edit.Kind);
        return new(new(repaired, kind), ordered);
    }

    internal static string? Restore(string target, IReadOnlyList<InverseEdit> edits)
    {
        if (target.Length > MaxTextLength) return null;
        var text = new StringBuilder(target);
        int boundary = text.Length;
        for (int i = edits.Count - 1; i >= 0; i--)
        {
            var edit = edits[i];
            if (edit.Offset < 0 || edit.Offset >= boundary) return null;
            boundary = edit.Offset;
            if (edit.Kind == ArabicRepairKind.QuestionMark && text[edit.Offset] == '؟' && edit.ExtraSpaces == 0)
                text[edit.Offset] = '?';
            else if (edit.Kind == ArabicRepairKind.RepeatedSpaces && text[edit.Offset] == ' ' &&
                edit.ExtraSpaces is > 0 and < MaxSpaceRun && text.Length + edit.ExtraSpaces <= MaxTextLength)
                text.Insert(edit.Offset + 1, " ", edit.ExtraSpaces);
            else return null;
        }
        return text.ToString();
    }
}
