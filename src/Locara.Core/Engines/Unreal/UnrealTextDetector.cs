using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Locara.Core;

public enum UnrealDetectionKind { Call, Speaker }
public enum UnrealDetectionConfidence { High, Review }
public sealed record UnrealDetection(UnrealDetectionKind Kind, UnrealDetectionConfidence Confidence, string Reason);

public static partial class UnrealTextDetector
{
    private static readonly HashSet<string> ExcludedMetadata = new(StringComparer.OrdinalIgnoreCase)
    {
        "ui", "gui", "widget", "widgets", "menu", "menus", "setting", "settings", "option", "options",
        "control", "controls", "button", "buttons", "toggle", "slider", "dropdown", "checkbox", "tooltip",
        "hud", "prompt", "prompts", "heading", "title", "description", "descriptions", "desc", "blurb", "blurbs",
        "tutorial", "tutorials", "lore", "codex", "journal", "encyclopedia", "inventory", "item", "items",
        "biography", "bios", "summary", "synopsis", "achievement", "preview", "placeholder",
        "graphics", "accessibility", "resolution", "volume", "warning", "subtitlepreview"
    };

    private static readonly HashSet<string> CallMetadata = new(StringComparer.OrdinalIgnoreCase)
    {
        "call", "calls", "phone", "telephone", "voicemail", "intercom", "radio"
    };

    private static readonly HashSet<string> SpeakerMetadata = new(StringComparer.OrdinalIgnoreCase)
    {
        "speaker", "speakers", "character", "characters", "npc", "npcs", "cast", "caller", "callers", "portrait"
    };

    private static readonly HashSet<string> CommonLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        "accept", "action", "apply", "back", "cancel", "close", "confirm", "continue", "default", "done",
        "exit", "go", "help", "hide", "hold", "look", "menu", "next", "no", "off", "ok", "on", "open",
        "options", "pause", "play", "previous", "quit", "restart", "resume", "retry", "run", "save",
        "settings", "show", "skip", "start", "stop", "unknown", "wait", "warning", "yes", "you",
        "hello", "hey", "listen", "thanks", "please", "good", "well", "sorry", "okay"
    };

    private static readonly (char Open, char Close)[] QuotePairs =
    [
        ('"', '"'), ('\'', '\''), ('“', '”'), ('‘', '’'), ('«', '»'), ('‹', '›'), ('„', '“'),
        ('‚', '‘'), ('「', '」'), ('『', '』'), ('《', '》'), ('〈', '〉'), ('＂', '＂')
    ];

    [GeneratedRegex(@"<(?<close>/)?(?<name>[A-Za-z][A-Za-z0-9_.-]*)?(?:[\s=][^<>]*)?>", RegexOptions.CultureInvariant)]
    private static partial Regex RichTextTags();

    [GeneratedRegex(@"\[/?(?:b|i|u|color|size|font)(?:=[^\[\]]+)?\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BbCodeTags();

    [GeneratedRegex(@"\{[^}]*\}|\$\([^)]*\)|%\d*\$?[sdif]|%[A-Za-z_]+%|\^[^^\r\n]+\^|<[^<>]+>|\[[^\[\]]+\]", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholders();

    [GeneratedRegex(@"[\p{Lu}]+(?=[\p{Lu}][\p{Ll}]|[^\p{L}]|$)|[\p{Lu}]?[\p{Ll}]+|[\p{Lo}\p{Lm}]+", RegexOptions.CultureInvariant)]
    private static partial Regex MetadataWords();

    [GeneratedRegex(@"^\p{L}[\p{L}\p{M}]*(?:['’\-]\p{L}[\p{L}\p{M}]*)*(?: \p{L}[\p{L}\p{M}]*(?:['’\-]\p{L}[\p{L}\p{M}]*)*){0,2}$", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();

    [GeneratedRegex(@"(?:^|[.!?。！？]\s+)(?<name>[^,،，.!?。！？\r\n]{2,48})(?=[,،，]\s*\p{L})|[,،，]\s*(?<name>[^,،，.!?。！？\r\n]{2,48})(?=[!?.。！？]|$)", RegexOptions.CultureInvariant)]
    private static partial Regex VocativePattern();

    public static IReadOnlyDictionary<string, UnrealDetection> Detect(IEnumerable<Unit> units, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(units);
        token.ThrowIfCancellationRequested();
        var knownNames = new HashSet<string>(StringComparer.Ordinal);
        var dialogue = new Dictionary<string, string>(StringComparer.Ordinal);
        var candidates = new List<(string Id, string Fingerprint, UnrealDetectionKind Kind, bool HasHint)>();
        var nameCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (Unit unit in units)
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(unit.Id) || !seen.Add(unit.Id) || unit.Source.Length > 8192
                || !TryReadText(unit.Source, out string text) || text.Length == 0 || Placeholders().IsMatch(text))
                continue;

            if (!UnrealArabicDisplayOptions.TryExtractTableParts(unit.Locator.AsSpan(), out string ns, out string key))
            {
                if (UnrealArabicDisplayOptions.IsStructuredTableLocator(unit.Locator))
                    continue;
                key = FieldSemantics.ExtractLeafKey(unit.Locator);
            }
            // Reject UI keys even when an acronym or number touches a control token (e.g. BTN01).
            if (HasMetadata(ns, ExcludedMetadata) || HasMetadata(key, ExcludedMetadata, excludeControls: true))
                continue;
            bool quoted = TryUnquote(text, out string prose);

            if (UnrealArabicDisplayOptions.IsAutomaticSubtitle(unit))
            {
                if (UnrealArabicDisplayOptions.IsSpeaker(unit))
                {
                    if (TryName(text, out string name))
                        knownNames.Add(name);
                }
                else if (IsProse(prose))
                {
                    string fingerprint = Normalize(prose);
                    if (!dialogue.TryGetValue(fingerprint, out string? previous)
                        || string.CompareOrdinal(prose, previous) < 0)
                        dialogue[fingerprint] = prose;
                }
                continue;
            }

            bool speakerHint = HasMetadata(ns, SpeakerMetadata) || HasMetadata(key, SpeakerMetadata);
            bool callHint = HasMetadata(ns, CallMetadata) || HasMetadata(key, CallMetadata);
            if (quoted || (!speakerHint && callHint && !TryName(text, out _)))
            {
                if (IsProse(prose))
                    candidates.Add((unit.Id, Normalize(prose), UnrealDetectionKind.Call, quoted));
                continue;
            }

            if (!TryName(text, out string normalizedName))
                continue;
            nameCounts[normalizedName] = nameCounts.GetValueOrDefault(normalizedName) + 1;
            candidates.Add((unit.Id, normalizedName, UnrealDetectionKind.Speaker, speakerHint));
        }

        var addresses = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string line in dialogue.Values)
        {
            token.ThrowIfCancellationRequested();
            var namesInLine = new HashSet<string>(StringComparer.Ordinal);
            foreach (Match match in VocativePattern().Matches(line))
            {
                if (TryName(match.Groups["name"].Value.Trim(), out string name)
                    && nameCounts.ContainsKey(name) && namesInLine.Add(name))
                    addresses[name] = addresses.GetValueOrDefault(name) + 1;
            }
        }

        var results = new Dictionary<string, UnrealDetection>(StringComparer.Ordinal);
        foreach (var candidate in candidates)
        {
            token.ThrowIfCancellationRequested();
            string fingerprint = candidate.Fingerprint;
            if (candidate.Kind == UnrealDetectionKind.Call)
            {
                results.Add(candidate.Id, dialogue.ContainsKey(fingerprint)
                    ? new(candidate.Kind, UnrealDetectionConfidence.High, "matched-dialogue")
                    : new(candidate.Kind, UnrealDetectionConfidence.Review, candidate.HasHint ? "quoted-prose" : "call-metadata"));
                continue;
            }

            bool known = knownNames.Contains(fingerprint);
            int addressCount = addresses.GetValueOrDefault(fingerprint);
            bool repeated = nameCounts[fingerprint] > 1;
            if (known && (candidate.HasHint || addressCount >= 2 || (repeated && addressCount == 1)))
                results.Add(candidate.Id, new(candidate.Kind, UnrealDetectionConfidence.High, "confirmed-speaker"));
            else if (repeated && addressCount >= 2)
                results.Add(candidate.Id, new(candidate.Kind, UnrealDetectionConfidence.High, "repeated-vocative"));
            else if (known || addressCount > 0 || candidate.HasHint)
                results.Add(candidate.Id, new(candidate.Kind, UnrealDetectionConfidence.Review,
                    known ? "known-name" : addressCount > 0 ? "vocative" : "speaker-metadata"));
        }

        token.ThrowIfCancellationRequested();
        return results.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static bool TryReadText(string source, out string text)
    {
        text = "";
        for (int i = 0; i < source.Length; i++)
        {
            if (!char.IsSurrogate(source[i])) continue;
            if (!char.IsSurrogatePair(source, i)) return false;
            i++;
        }

        if (!source.Contains('<'))
        {
            text = (source.Contains('[') ? BbCodeTags().Replace(source, "") : source).Trim();
            return true;
        }

        var openTags = new Stack<string>();
        foreach (Match tag in RichTextTags().Matches(source))
        {
            string name = tag.Groups["name"].Value;
            if (tag.Groups["close"].Success)
            {
                if (!openTags.TryPop(out string? opening) || (name.Length > 0
                    && !opening.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    return false;
            }
            else if (name.Length > 0 && !tag.ValueSpan.EndsWith("/>", StringComparison.Ordinal)
                && !name.Equals("img", StringComparison.OrdinalIgnoreCase)
                && !name.Equals("br", StringComparison.OrdinalIgnoreCase))
            {
                openTags.Push(name);
            }
        }
        if (openTags.Count > 0) return false;

        text = BbCodeTags().Replace(RichTextTags().Replace(source, ""), "").Trim();
        return true;
    }

    private static bool HasMetadata(string value, HashSet<string> words, bool excludeControls = false)
    {
        var lookup = words.GetAlternateLookup<ReadOnlySpan<char>>();
        foreach (var match in MetadataWords().EnumerateMatches(value))
        {
            var word = value.AsSpan(match.Index, match.Length);
            if (lookup.Contains(word) || (excludeControls && UnrealArabicDisplayOptions.IsUiControlToken(word)))
                return true;
        }
        return false;
    }

    private static bool TryUnquote(string text, out string prose)
    {
        prose = text;
        if (text.Length < 3) return false;
        foreach ((char open, char close) in QuotePairs)
        {
            if (text[0] != open || text[^1] != close) continue;
            prose = text[1..^1].Trim();
            return true;
        }
        return false;
    }

    private static bool IsProse(string text) => text.Count(char.IsLetter) >= 4
        && (text.Any(char.IsWhiteSpace) || text.EndsWith('.') || text.EndsWith('!') || text.EndsWith('?')
            || text.EndsWith('。') || text.EndsWith('！') || text.EndsWith('？') || text.EndsWith('؟')
            || text.Any(character => character is >= '\u3040' and <= '\u9FFF' or >= '\uAC00' and <= '\uD7A3'));

    private static bool TryName(string text, out string name)
    {
        name = "";
        if (text.Length is < 2 or > 48 || !NamePattern().IsMatch(text))
            return false;
        foreach (string part in text.Split(' '))
        {
            // Caseless scripts are allowed. In cased scripts a name starts with an uppercase letter.
            if (char.IsLower(part[0]) || CommonLabels.Contains(part))
                return false;
        }

        name = Normalize(text);
        return true;
    }

    private static string Normalize(string text)
    {
        var result = new StringBuilder(text.Length);
        bool boundary = false;
        foreach (Rune rune in text.Normalize(NormalizationForm.FormKC).EnumerateRunes())
        {
            if (Rune.IsLetterOrDigit(rune) || Rune.GetUnicodeCategory(rune) is
                UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark)
            {
                if (boundary && result.Length > 0) result.Append(' ');
                result.Append(Rune.ToUpperInvariant(rune));
                boundary = false;
            }
            else if (rune.Value is 0x27 or 0x2019 or 0x2018 or 0x02BC)
                result.Append('\'');
            else if (Rune.IsWhiteSpace(rune))
                boundary = true;
        }
        return result.ToString();
    }
}
