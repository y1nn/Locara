using System.Runtime.CompilerServices;
using System.Text;

namespace Locara.Core;

public sealed record GlossaryTermViolation(string TermSource, string ExpectedArabic, bool IsExactSourceMatch);

public sealed record GlossaryUnitViolation(Unit Unit, IReadOnlyList<GlossaryTermViolation> Violations)
{
    public string Summary => string.Join(" · ",
        Violations.Select(v => $"«{v.TermSource}» ← المطلوب «{v.ExpectedArabic}»"));
}

public sealed record GlossaryAuditReport(
    int ScannedUnits,
    int ManualTermCount,
    IReadOnlyList<GlossaryUnitViolation> Items)
{
    public int ViolatingUnitCount => Items.Count;
    public int TotalTermViolations => Items.Sum(item => item.Violations.Count);
    public int ExactFixableCount => Items.Count(item => item.Violations.Count == 1 && item.Violations[0].IsExactSourceMatch);
}

/// <summary>
/// Immutable pre-filtered, length-sorted glossary matcher with cached Arabic normalization and stems.
/// </summary>
public sealed class CompiledGlossary
{
    internal readonly record struct CompiledTerm(
        string TermSource,
        string ExpectedArabic,
        string[] RawStems,
        string NormalizedExpectedArabic,
        string[] NormalizedStems,
        ulong StartBitLo,
        ulong StartBitHi,
        bool HasAsciiStartBit);

    public static CompiledGlossary Empty { get; } = new([]);

    internal CompiledTerm[] Entries { get; }

    public int Count => Entries.Length;
    public bool IsEmpty => Entries.Length == 0;

    internal CompiledGlossary(CompiledTerm[] entries)
    {
        Entries = entries;
    }
}

/// <summary>
/// Audits translated/approved units against the project's authoritative manual glossary
/// using token-masked source matching and Arabic morphological normalization.
/// </summary>
public static class GlossaryConsistencyChecker
{
    public static CompiledGlossary Compile(IReadOnlyDictionary<string, string>? manualGlossary)
    {
        if (manualGlossary == null || manualGlossary.Count == 0)
            return CompiledGlossary.Empty;

        var list = new List<CompiledGlossary.CompiledTerm>(manualGlossary.Count);
        foreach (var (rawKey, rawVal) in manualGlossary.OrderByDescending(kv => (kv.Key ?? "").Length))
        {
            string termSource = (rawKey ?? "").Trim();
            string expectedArabic = (rawVal ?? "").Trim();
            if (termSource.Length == 0 || expectedArabic.Length == 0)
                continue;

            string[] rawStems = BuildArabicStems(expectedArabic);
            string normalizedExpected = NormalizeArabic(expectedArabic);
            string[] normalizedStems = normalizedExpected.Length > 0
                ? BuildArabicStems(normalizedExpected)
                : [];

            ulong startBitLo = 0;
            ulong startBitHi = 0;
            bool hasAsciiStart = false;
            uint c0 = termSource[0];
            if (c0 < 128)
            {
                if (c0 is >= 'A' and <= 'Z')
                    c0 += 32;
                if (c0 < 64)
                    startBitLo = 1UL << (int)c0;
                else
                    startBitHi = 1UL << (int)(c0 - 64);
                hasAsciiStart = true;
            }

            list.Add(new CompiledGlossary.CompiledTerm(
                termSource,
                expectedArabic,
                rawStems,
                normalizedExpected,
                normalizedStems,
                startBitLo,
                startBitHi,
                hasAsciiStart));
        }

        return list.Count == 0 ? CompiledGlossary.Empty : new CompiledGlossary([.. list]);
    }

    [OverloadResolutionPriority(1)]
    public static IReadOnlyList<GlossaryTermViolation> CheckUnit(
        string? source,
        string? target,
        IReadOnlyDictionary<string, string>? manualGlossary,
        string engine = "")
    {
        if (manualGlossary == null || manualGlossary.Count == 0
            || string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(target))
            return [];

        return CheckUnit(source, target, Compile(manualGlossary), engine);
    }

    public static IReadOnlyList<GlossaryTermViolation> CheckUnit(
        string? source,
        string? target,
        CompiledGlossary? compiled,
        string engine = "")
    {
        if (compiled == null || compiled.IsEmpty
            || string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(target))
            return [];

        string maskedSource = Tokens.Mask(source, engine).Text;
        if (maskedSource.Length == 0)
            return [];

        ulong startMaskLo = 0;
        ulong startMaskHi = 0;
        bool prevAlnum = false;
        foreach (char ch in maskedSource)
        {
            bool isAlnum = char.IsLetterOrDigit(ch);
            if (!prevAlnum)
            {
                uint u = ch;
                if (u is >= 'A' and <= 'Z')
                    u += 32;
                if (u < 64)
                    startMaskLo |= 1UL << (int)u;
                else if (u < 128)
                    startMaskHi |= 1UL << (int)(u - 64);
                else
                {
                    startMaskLo = ulong.MaxValue;
                    startMaskHi = ulong.MaxValue;
                }
            }
            prevAlnum = isAlnum;
        }

        string? trimmedSource = null;
        string? trimmedTarget = null;
        string? normalizedTarget = null;
        List<GlossaryTermViolation>? violations = null;

        foreach (ref readonly var entry in compiled.Entries.AsSpan())
        {
            if (maskedSource.Length < entry.TermSource.Length)
                continue;

            if (entry.HasAsciiStartBit
                && ((startMaskLo & entry.StartBitLo) | (startMaskHi & entry.StartBitHi)) == 0)
                continue;

            if (!LiveGlossary.ContainsWholeTerm(maskedSource, entry.TermSource, allowEnglishPlurals: false))
                continue;

            trimmedTarget ??= target.Trim();
            normalizedTarget ??= NormalizeArabic(trimmedTarget);

            if (ContainsExpectedArabic(trimmedTarget, normalizedTarget, entry))
                continue;

            trimmedSource ??= source.Trim();
            bool isExact = string.Equals(trimmedSource, entry.TermSource, StringComparison.OrdinalIgnoreCase);
            violations ??= [];
            violations.Add(new GlossaryTermViolation(entry.TermSource, entry.ExpectedArabic, isExact));
        }

        return violations ?? (IReadOnlyList<GlossaryTermViolation>)[];
    }

    public static GlossaryAuditReport AuditProject(ProjectStore store, IEnumerable<Unit>? scope = null)
    {
        var manualGlossary = store.Glossary();
        if (manualGlossary.Count == 0)
            return new(0, 0, []);

        var compiled = Compile(manualGlossary);
        string engine = new ProjectSettings(store).ScannedEngine;
        var units = scope ?? store.Units(limit: -1);

        int scanned = 0;
        var items = new List<GlossaryUnitViolation>();
        foreach (var unit in units)
        {
            if (unit.Status is not ("translated" or "imported" or "approved") || string.IsNullOrWhiteSpace(unit.Target))
                continue;

            scanned++;
            if (!compiled.IsEmpty)
            {
                var violations = CheckUnit(unit.Source, unit.Target, compiled, engine);
                if (violations.Count > 0)
                    items.Add(new GlossaryUnitViolation(unit, violations));
            }
        }

        return new(scanned, manualGlossary.Count, items);
    }

    public static int ApplyExactTermFixes(
        ProjectStore store,
        IReadOnlyList<GlossaryUnitViolation> violations,
        bool approve = false)
    {
        if (violations.Count == 0) return 0;

        string engine = new ProjectSettings(store).ScannedEngine;
        var edits = new List<(Unit Unit, bool Approve)>();

        foreach (var item in violations)
        {
            if (item.Violations.Count != 1 || !item.Violations[0].IsExactSourceMatch)
                continue;

            string expected = item.Violations[0].ExpectedArabic;
            var current = store.UnitsById(item.Unit.Id);
            if (current == null) continue;
            if (!string.Equals(current.Source.Trim(), item.Violations[0].TermSource, StringComparison.OrdinalIgnoreCase))
                continue;
            if (Tokens.Validate(current.Source, expected, engine).Length != 0)
                continue;

            bool keepApproved = approve || current.Status == "approved";
            current.Target = expected;
            edits.Add((current, keepApproved));
        }

        if (edits.Count == 0) return 0;
        store.SavePage(edits);
        return edits.Count;
    }

    internal static bool ContainsExpectedArabic(string rawTarget, string normalizedTarget, string expectedArabic)
    {
        if (SmartQaEvaluator.ContainsArabicTermOrStem(rawTarget, expectedArabic))
            return true;

        string normalizedExpected = NormalizeArabic(expectedArabic);
        if (normalizedExpected.Length == 0)
            return true;

        return SmartQaEvaluator.ContainsArabicTermOrStem(normalizedTarget, normalizedExpected);
    }

    private static bool ContainsExpectedArabic(
        string rawTarget,
        string normalizedTarget,
        in CompiledGlossary.CompiledTerm entry)
    {
        if (ContainsPrecomputedArabic(rawTarget, entry.ExpectedArabic, entry.RawStems))
            return true;

        if (entry.NormalizedExpectedArabic.Length == 0)
            return true;

        return ContainsPrecomputedArabic(normalizedTarget, entry.NormalizedExpectedArabic, entry.NormalizedStems);
    }

    private static bool ContainsPrecomputedArabic(string arabicDraft, string expectedArabicTerm, string[] stems)
    {
        if (arabicDraft.Contains(expectedArabicTerm, StringComparison.Ordinal))
            return true;

        if (stems.Length == 0)
            return false;

        foreach (string stem in stems)
        {
            if (arabicDraft.Contains(stem, StringComparison.Ordinal))
                continue;
            if (stem.Length >= 3 && stem[^1] is 'ه' or 'ة')
            {
                string taStem = string.Concat(stem.AsSpan(0, stem.Length - 1), "ت");
                if (arabicDraft.Contains(taStem, StringComparison.Ordinal))
                    continue;
            }
            return false;
        }
        return true;
    }

    private static string[] BuildArabicStems(string expectedArabicTerm)
    {
        string[] tokens = expectedArabicTerm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < tokens.Length; i++)
        {
            string tok = tokens[i];
            if (tok.StartsWith("ال", StringComparison.Ordinal) && tok.Length >= 4)
                tokens[i] = tok[2..];
        }
        return tokens;
    }

    internal static string NormalizeArabic(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            // Strip Arabic combining diacritics & tatweel
            if ((c is >= '\u064B' and <= '\u065F') || c == '\u0670' || c == '\u0640')
                continue;

            char mapped = c switch
            {
                'أ' or 'إ' or 'آ' or 'ٱ' => 'ا',
                'ى' => 'ي',
                'ة' => 'ه',
                _ => c
            };
            sb.Append(mapped);
        }
        return sb.ToString();
    }
}
