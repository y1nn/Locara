using System.Buffers;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Locara.Core;

public sealed record MinedTerm(string Term, int Count, bool IsSpeaker, string Sample);

public sealed record ContextLine(
    string Source,
    string Target,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Speaker = null);

public sealed record SceneLane(int LaneId, string Section, int PreferredWorker, TeamBatch[] Batches);

/// <summary>
/// Local zero-cost proper-noun and speaker miner that inspects project batches before translation
/// so the Lore &amp; Glossary Bot can build a consistent Arabic terminology sheet in a single pass.
/// </summary>
public static partial class GameTermMiner
{
    private static readonly HashSet<string> CommonEnglishStopwords = new(StringComparer.OrdinalIgnoreCase)
    {
        "The", "This", "That", "These", "Those", "There", "Their", "They", "Them", "Then", "Than",
        "You", "Your", "Yours", "Yourself", "We", "Our", "Ours", "She", "Her", "Hers", "Him", "His",
        "Who", "What", "Where", "When", "Why", "How", "Which", "While", "With", "Without", "Within",
        "From", "Into", "Onto", "Upon", "Over", "Under", "After", "Before", "Between", "Through",
        "And", "But", "For", "Nor", "Not", "Only", "Just", "Also", "Very", "More", "Most", "Some", "Any", "All",
        "Yes", "No", "Ok", "Okay", "Cancel", "Back", "Next", "Previous", "Continue", "Confirm", "Close",
        "Start", "Play", "Resume", "Pause", "Quit", "Exit", "Save", "Load", "Delete", "Reset", "Apply",
        "Menu", "Main", "Options", "Settings", "Audio", "Video", "Graphics", "Controls", "Language", "Credits",
        "Volume", "Music", "Sound", "Effects", "Fullscreen", "Windowed", "Resolution", "Quality",
        "Press", "Hold", "Click", "Tap", "Select", "Choose", "Enter", "Space", "Shift", "Ctrl", "Alt", "Tab", "Esc",
        "New", "Game", "Level", "Chapter", "Stage", "Part", "Day", "Night", "Time", "Score", "High", "Low", "Off", "On",
        "Seek", "Talk", "Speak", "Open", "Take", "Give", "Use", "Equip", "Drop", "Buy", "Sell", "Help", "Welcome"
    };

    private static readonly HashSet<string> NonSpeakerNoise = new(StringComparer.OrdinalIgnoreCase)
    {
        "note", "tip", "hint", "warning", "error", "alert", "info", "notice", "status", "version", "ver",
        "hp", "mp", "xp", "exp", "ui", "gui", "hud", "btn", "button", "buttons", "label", "labels",
        "title", "titles", "header", "headers", "heading", "headings", "text", "texts", "string", "strings",
        "item", "items", "quest", "quests", "skill", "skills", "name", "names", "desc", "description",
        "message", "messages", "msg", "dialog", "dialogue", "line", "lines", "row", "rows", "col", "column",
        "key", "keys", "value", "values", "id", "ids", "index", "default", "none", "null", "true", "false",
        "system", "event", "events", "page", "pages", "list", "map", "common", "actors", "classes",
        "weapons", "armors", "enemies", "troops", "states", "animations", "tilesets", "commonevents",
        "stringtable", "entries", "entry", "data", "config", "setting", "tab", "tabs", "popup", "modal",
        "tooltip", "prompt", "banner", "toast", "nav", "footer", "sidebar", "objective", "reward",
        "requires", "required", "effect", "duration", "cooldown", "range", "damage", "armor", "weight",
        "type", "category", "class", "slot", "quantity", "amount", "count", "total", "remaining",
        "player", "speaker", "context", "source", "target", "translation", "comment", "comments",
        "intro", "outro", "tutorial", "act", "scene", "prologue", "epilogue", "ending",
        "choice", "choices", "general", "misc", "test", "debug", "generic", "unknown",
        "narration", "subtitle", "subtitles", "caption", "captions", "cutscene"
    };

    private static readonly HashSet<string> LeadingActionVerbs = new(StringComparer.OrdinalIgnoreCase)
    {
        "The", "A", "An", "To", "In", "On", "At", "Of", "For", "With", "From", "Near", "Inside",
        "Press", "Hold", "Click", "Seek", "Talk", "Speak", "Meet", "Find", "Visit", "Enter", "Leave", "Welcome"
    };

    [GeneratedRegex(@"^(?<sp>[A-Z][A-Za-z0-9_'\-]{1,22}(?:\s+[A-Z][A-Za-z0-9_'\-]{1,18})?):\s+\S", RegexOptions.Compiled)]
    private static partial Regex LineSpeakerPrefix();

    [GeneratedRegex(@"(?:(?i:speaker)\s*=\s*(?:""(?<sp>[^""\r\n]{2,32})""|(?<sp>[A-Za-z][A-Za-z0-9_'\-]{1,22}))|^\[(?<sp>[A-Z][A-Za-z0-9_'\-]{1,22}(?:\s+[A-Z][A-Za-z0-9_'\-]{1,18})?)\]$)", RegexOptions.Compiled)]
    private static partial Regex ContextSpeakerPattern();

    [GeneratedRegex(@"^[A-Za-z]{2,20}$", RegexOptions.Compiled)]
    private static partial Regex BareRenpySpeakerPattern();

    [GeneratedRegex(@"(?:^|[/\\.\s:\-])(?:dlg|dialog|dialogue|vo|voice|char|character|npc|conv|convo|talk|bark|banter|chatter|speech|spk|speaker)[_\-](?<sp>[A-Za-z]{2,20})(?:[_\-\d.\s/\\]|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex DialogueKeySpeakerPattern();

    [GeneratedRegex(@"\{[^{}\r\n]+\}|\[[^\[\]\r\n]+\]|<[^<>\r\n]+>", RegexOptions.Compiled)]
    private static partial Regex InlineMarkupOrPlaceholderPattern();

    [GeneratedRegex(@"\b[A-Z][a-z]{2,}(?:\s+[A-Z][a-z]{2,}){1,2}\b", RegexOptions.Compiled)]
    private static partial Regex TitlePhrasePattern();

    [GeneratedRegex(@"(?<![.!?""\n\r]\s*)(?<!^)\b[A-Z][a-z]{3,18}\b", RegexOptions.Compiled)]
    private static partial Regex MidSentenceProperNounPattern();

    internal static bool IsStopword(string term) =>
        string.IsNullOrWhiteSpace(term) || CommonEnglishStopwords.Contains(term.Trim());

    public static bool TryExtractSpeaker(string? source, string? context, out string speaker)
    {
        if (!string.IsNullOrWhiteSpace(source))
        {
            var lineSp = LineSpeakerPrefix().Match(source.TrimStart());
            if (lineSp.Success)
            {
                string cand = lineSp.Groups["sp"].Value.Trim();
                if (IsValidSpeakerCandidate(cand))
                {
                    speaker = cand;
                    return true;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(context))
        {
            string ctx = context.Trim();

            var ctxSp = ContextSpeakerPattern().Match(ctx);
            if (ctxSp.Success)
            {
                string cand = ctxSp.Groups["sp"].Value.Trim();
                if (IsValidSpeakerCandidate(cand))
                {
                    speaker = cand;
                    return true;
                }
            }

            // Ren'Py quoted character name: e.g., "\"Captain Vance\""
            if (ctx.Length >= 4 && ctx[0] == '"' && ctx[^1] == '"')
            {
                string inner = ctx[1..^1].Trim();
                if (IsValidSpeakerCandidate(inner))
                {
                    speaker = inner;
                    return true;
                }
            }

            // Ren'Py bare clean character tag: e.g., "sylvie", "aldric" (2-20 letters, non-stopword/non-noise)
            if (BareRenpySpeakerPattern().IsMatch(ctx) && IsValidSpeakerCandidate(ctx))
            {
                speaker = ctx;
                return true;
            }

            // Dialogue key prefixes: e.g., "dlg_elena_01", "vo_aldric_intro", "char_sylvie_greet"
            var keySp = DialogueKeySpeakerPattern().Match(ctx);
            if (keySp.Success)
            {
                string cand = keySp.Groups["sp"].Value.Trim();
                if (IsValidSpeakerCandidate(cand))
                {
                    speaker = cand;
                    return true;
                }
            }
        }

        speaker = "";
        return false;
    }

    private static bool IsValidSpeakerCandidate(string candidate)
    {
        string s = candidate.Trim();
        if (s.Length < 2 || s.Length > 32) return false;
        if (s.Contains("__LOCARA_", StringComparison.Ordinal)) return false;
        if (!char.IsLetter(s[0])) return false;
        if (s.AsSpan().IndexOfAny(['/', '\\', ':', '[', ']', '{', '}', '=', '"', '\n', '\r']) >= 0) return false;
        if (IsStopword(s) || NonSpeakerNoise.Contains(s)) return false;

        string[] parts = s.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is 0 or > 3) return false;
        if (NonSpeakerNoise.Contains(parts[0])) return false;

        bool hasNonNoiseWord = false;
        foreach (string part in parts)
        {
            if (!char.IsLetter(part[0])) return false;
            if (!IsStopword(part) && !NonSpeakerNoise.Contains(part))
                hasNonNoiseWord = true;
        }
        return hasNonNoiseWord;
    }

    public static IReadOnlyList<MinedTerm> ExtractRecurringTerms(
        IReadOnlyList<TeamBatch> batches,
        IReadOnlyDictionary<string, string>? manualGlossary = null,
        int maxTerms = 40)
    {
        var ignored = manualGlossary != null
            ? new HashSet<string>(manualGlossary.Keys, StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var counts = new Dictionary<string, (string Canonical, int Hits, bool Speaker, string Sample)>(StringComparer.OrdinalIgnoreCase);

        void Record(string rawTerm, bool isSpeaker, string sampleLine)
        {
            string cleaned = TrimLeadingStopwords(rawTerm.Trim());
            if (cleaned.Length < 3 || cleaned.Length > 45) return;
            if (cleaned.Contains("__LOCARA_", StringComparison.Ordinal)) return;
            if (ignored.Contains(cleaned) || CommonEnglishStopwords.Contains(cleaned)) return;

            string snippet = sampleLine.Length <= 110 ? sampleLine : sampleLine[..110] + "…";
            if (counts.TryGetValue(cleaned, out var prev))
            {
                string canonical = char.IsLower(prev.Canonical[0]) && char.IsUpper(cleaned[0])
                    ? cleaned
                    : prev.Canonical;
                counts[cleaned] = (canonical, prev.Hits + 1, prev.Speaker || isSpeaker, prev.Sample);
            }
            else
            {
                counts[cleaned] = (cleaned, 1, isSpeaker, snippet);
            }
        }

        foreach (var batch in batches)
        {
            foreach (var row in batch.Rows)
            {
                string src = row.Source ?? "";
                if (string.IsNullOrWhiteSpace(src)) continue;

                if (TryExtractSpeaker(src, row.Context, out string extractedSpeaker))
                    Record(extractedSpeaker, isSpeaker: true, src);

                string cleanSrc = InlineMarkupOrPlaceholderPattern().Replace(src, " ");
                var phraseSpans = new List<(int Start, int End)>();
                foreach (Match m in TitlePhrasePattern().Matches(cleanSrc))
                {
                    phraseSpans.Add((m.Index, m.Index + m.Length));
                    Record(m.Value, isSpeaker: false, src);
                }

                foreach (Match m in MidSentenceProperNounPattern().Matches(cleanSrc))
                {
                    bool insidePhrase = phraseSpans.Any(s => m.Index >= s.Start && m.Index < s.End);
                    if (!insidePhrase)
                        Record(m.Value, isSpeaker: false, src);
                }
            }
        }

        return counts.Values
            .Where(v => (v.Speaker && v.Hits >= 2) || v.Hits >= 3)
            .OrderByDescending(v => v.Speaker)
            .ThenByDescending(v => v.Hits)
            .ThenBy(v => v.Canonical, StringComparer.OrdinalIgnoreCase)
            .Take(Math.Max(1, maxTerms))
            .Select(v => new MinedTerm(v.Canonical, v.Hits, v.Speaker, v.Sample))
            .ToList();
    }

    private static string TrimLeadingStopwords(string phrase)
    {
        string[] parts = phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int start = 0;
        while (start < parts.Length - 1 && LeadingActionVerbs.Contains(parts[start]))
            start++;
        return start == 0 ? phrase : string.Join(' ', parts[start..]);
    }
}

/// <summary>
/// Organizes batches into contiguous scene lanes so a single Translator Bot owns a consecutive
/// run of dialogue/UI lines from start to finish rather than interleaving workers mid-conversation.
/// </summary>
public static class SceneLaneBuilder
{
    public static IReadOnlyList<SceneLane> BuildLanes(
        IReadOnlyList<TeamBatch> batches,
        int workers,
        bool fastMode,
        IReadOnlyDictionary<string, int>? preferredWorkers = null)
    {
        if (batches.Count == 0) return [];
        int effectiveWorkers = Math.Max(1, workers);
        var bySection = batches
            .GroupBy(b => b.Section, StringComparer.Ordinal)
            .Select(g => (Section: g.Key, Batches: g.OrderBy(b => b.Id).ToArray()))
            .ToList();

        var lanes = new List<SceneLane>();
        int nextLaneId = 1;

        if (effectiveWorkers == 1)
        {
            foreach (var (sec, secBatches) in bySection)
                lanes.Add(new SceneLane(nextLaneId++, sec, 1, secBatches));
            return lanes;
        }

        // Split oversized sections into contiguous chapter slices while keeping smaller sections whole.
        // In smart/team modes, enforce >= 2 batches per slice to preserve rolling scene continuity;
        // in fastMode, allow 1-batch slices when needed to saturate all requested parallel workers.
        int minBatchesPerSlice = fastMode ? 1 : 2;
        int totalBatches = batches.Count;
        double avgPerWorker = Math.Max(1.0, (double)totalBatches / effectiveWorkers);
        int nextWorker = 0;

        foreach (var (sec, secBatches) in bySection)
        {
            int maxPossibleSlices = Math.Max(1, secBatches.Length / minBatchesPerSlice);
            int sliceCount = 1;
            if (bySection.Count < effectiveWorkers)
            {
                int proportionalTarget = Math.Max(1, (int)Math.Round(secBatches.Length / Math.Max(1.0, totalBatches) * effectiveWorkers));
                sliceCount = Math.Clamp(proportionalTarget, 1, Math.Min(effectiveWorkers, maxPossibleSlices));
            }
            else if (secBatches.Length >= Math.Max(4, (int)Math.Ceiling(avgPerWorker * 1.6)) && maxPossibleSlices >= 2)
            {
                int skewedTarget = Math.Max(2, (int)Math.Round(secBatches.Length / avgPerWorker));
                sliceCount = Math.Clamp(skewedTarget, 1, Math.Min(effectiveWorkers, maxPossibleSlices));
            }

            if (sliceCount <= 1)
            {
                int worker = preferredWorkers != null && preferredWorkers.TryGetValue(sec, out int pw) && pw >= 1 && pw <= effectiveWorkers
                    ? pw
                    : ((nextWorker++) % effectiveWorkers) + 1;
                lanes.Add(new SceneLane(nextLaneId++, sec, worker, secBatches));
                continue;
            }

            int baseSize = secBatches.Length / sliceCount;
            int remainder = secBatches.Length % sliceCount;
            int offset = 0;
            for (int s = 0; s < sliceCount; s++)
            {
                int take = baseSize + (s < remainder ? 1 : 0);
                var slice = secBatches[offset..(offset + take)];
                offset += take;
                int worker = ((nextWorker++) % effectiveWorkers) + 1;
                lanes.Add(new SceneLane(nextLaneId++, sec, worker, slice));
            }
        }

        return lanes;
    }
}

/// <summary>
/// Thread-safe shared terminology memory across all active bots in a run.
/// Manual user glossary entries always remain authoritative and can never be overwritten by bots.
/// </summary>
public sealed class LiveGlossary
{
    private readonly Dictionary<string, (string Key, string Value)> manual = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (string Key, string Value, bool IsAuthoritative)> bot = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> conflicts = new(StringComparer.OrdinalIgnoreCase);

    public LiveGlossary(
        IReadOnlyDictionary<string, string>? manualGlossary = null,
        IReadOnlyDictionary<string, string>? initialBotGlossary = null)
    {
        if (manualGlossary != null)
        {
            foreach (var (k, v) in manualGlossary)
            {
                string key = (k ?? "").Trim();
                string val = (v ?? "").Trim();
                if (key.Length > 0 && val.Length > 0)
                    manual[key] = (key, val);
            }
        }
        if (initialBotGlossary != null)
            TryAddBotTerms(initialBotGlossary, overwrite: true, isAuthoritative: true);
    }

    public int BotTermCount => bot.Count;

    public Dictionary<string, string> ExportBotTerms() =>
        bot.Values.ToDictionary(v => v.Key, v => v.Value, StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, string[]> GetConflicts() =>
        conflicts.ToDictionary(
            kv => kv.Key,
            kv => kv.Value.Keys.OrderBy(v => v, StringComparer.Ordinal).ToArray(),
            StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, string> TryAddBotTerms(
        IReadOnlyDictionary<string, string>? candidateTerms,
        bool overwrite = true,
        bool isAuthoritative = false)
    {
        var accepted = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (candidateTerms == null || candidateTerms.Count == 0) return accepted;

        foreach (var (rawKey, rawVal) in candidateTerms)
        {
            string key = (rawKey ?? "").Trim();
            string val = (rawVal ?? "").Trim();
            if (key.Length < 2 || key.Length > 80 || val.Length < 1 || val.Length > 100) continue;
            if (key.Contains("__LOCARA_", StringComparison.Ordinal) || val.Contains("__LOCARA_", StringComparison.Ordinal)) continue;
            if (manual.ContainsKey(key)) continue; // Manual user glossary is strictly authoritative
            if (!key.Any(char.IsLetter)) continue;
            if (IsRejectedBotTermKey(key)) continue;

            if (overwrite)
            {
                bot[key] = (key, val, isAuthoritative);
                if (isAuthoritative)
                    conflicts.TryRemove(key, out _);
                accepted[key] = val;
            }
            else if (bot.TryAdd(key, (key, val, isAuthoritative)))
            {
                accepted[key] = val;
            }
            else if (bot.TryGetValue(key, out var existing)
                && !string.Equals(existing.Value, val, StringComparison.Ordinal))
            {
                var variants = conflicts.GetOrAdd(
                    existing.Key,
                    static _ => new ConcurrentDictionary<string, byte>(StringComparer.Ordinal));
                variants.TryAdd(existing.Value, 0);
                variants.TryAdd(val, 0);
            }
        }
        return accepted;
    }

    public Dictionary<string, string> MatchForTexts(IEnumerable<string> texts, int maxMatches = 60)
    {
        string combined = string.Join('\n', texts.Where(t => !string.IsNullOrWhiteSpace(t)));
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (combined.Length == 0 || maxMatches <= 0) return result;

        foreach (var entry in manual.Values
            .OrderByDescending(e => e.Key.Length)
            .ThenBy(e => e.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (ContainsWholeTerm(combined, entry.Key))
            {
                result[entry.Key] = entry.Value;
                if (result.Count >= maxMatches) return result;
            }
        }

        var botSnapshot = bot.Values.ToArray();

        foreach (var entry in botSnapshot
            .Where(e => e.IsAuthoritative)
            .OrderByDescending(e => e.Key.Length)
            .ThenBy(e => e.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (result.ContainsKey(entry.Key)) continue;
            if (ContainsWholeTerm(combined, entry.Key))
            {
                result[entry.Key] = entry.Value;
                if (result.Count >= maxMatches) return result;
            }
        }

        foreach (var entry in botSnapshot
            .Where(e => !e.IsAuthoritative)
            .OrderByDescending(e => e.Key.Length)
            .ThenBy(e => e.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (result.ContainsKey(entry.Key)) continue;
            if (ContainsWholeTerm(combined, entry.Key))
            {
                result[entry.Key] = entry.Value;
                if (result.Count >= maxMatches) return result;
            }
        }

        return result;
    }

    private static bool IsRejectedBotTermKey(string key)
    {
        if (GameTermMiner.IsStopword(key))
            return true;

        if (key.StartsWith("The ", StringComparison.OrdinalIgnoreCase) && GameTermMiner.IsStopword(key[4..]))
            return true;

        if (key.AsSpan().IndexOfAny(['.', '?', '!', '\n', '\r']) >= 0)
            return true;

        if (key.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > 5)
            return true;

        return false;
    }

    internal static bool ContainsWholeTerm(string haystack, string term, bool allowEnglishPlurals = true)
    {
        if (string.IsNullOrEmpty(term) || string.IsNullOrEmpty(haystack))
            return false;

        bool allowEnglishInflection = allowEnglishPlurals && term.Length >= 2 && IsAsciiLetter(term[^1]);

        if (haystack.Length >= term.Length)
        {
            int idx = 0;
            while ((idx = haystack.IndexOf(term, idx, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                bool startOk = idx == 0 || !char.IsLetterOrDigit(haystack[idx - 1]);
                if (startOk)
                {
                    int after = idx + term.Length;
                    // Exact match or possessive ('s / ’s, since apostrophe is non-alphanumeric)
                    if (after >= haystack.Length || !char.IsLetterOrDigit(haystack[after]))
                        return true;

                    if (allowEnglishInflection)
                    {
                        // Regular plural: term + "s"
                        if (haystack[after] is 's' or 'S'
                            && (after + 1 >= haystack.Length || !char.IsLetterOrDigit(haystack[after + 1])))
                            return true;

                        // Regular plural: term + "es"
                        if (after + 1 < haystack.Length
                            && haystack[after] is 'e' or 'E'
                            && haystack[after + 1] is 's' or 'S'
                            && (after + 2 >= haystack.Length || !char.IsLetterOrDigit(haystack[after + 2])))
                            return true;
                    }
                }
                idx += 1;
            }
        }

        // Regular consonant + 'y' -> "ies" plural (e.g. "Spy" -> "Spies")
        if (allowEnglishPlurals && term.Length >= 3 && term[^1] is 'y' or 'Y' && IsAsciiConsonant(term[^2]))
        {
            string iesVariant = string.Concat(term.AsSpan(0, term.Length - 1), "ies");
            if (haystack.Length >= iesVariant.Length)
            {
                int idx = 0;
                while ((idx = haystack.IndexOf(iesVariant, idx, StringComparison.OrdinalIgnoreCase)) >= 0)
                {
                    bool startOk = idx == 0 || !char.IsLetterOrDigit(haystack[idx - 1]);
                    int after = idx + iesVariant.Length;
                    bool endOk = after >= haystack.Length || !char.IsLetterOrDigit(haystack[after]);
                    if (startOk && endOk) return true;
                    idx += 1;
                }
            }
        }

        return false;
    }

    private static bool IsAsciiLetter(char c) => c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z');

    private static bool IsAsciiConsonant(char c)
    {
        char lo = char.ToLowerInvariant(c);
        return lo is >= 'a' and <= 'z' and not ('a' or 'e' or 'i' or 'o' or 'u');
    }
}

/// <summary>
/// Maintains a bounded multi-turn conversation history and rolling translated-line window
/// for a single contiguous scene lane.
/// </summary>
public sealed class SceneSessionState(int maxTurns = 2, int maxHistoryChars = 2400, int maxContextLines = 6)
{
    private readonly Lock sync = new();
    private readonly List<(ChatTurn User, ChatTurn Assistant)> turns = [];
    private readonly List<ContextLine> contextTail = [];

    public void SeedContextTail(IEnumerable<ContextLine>? priorLines)
    {
        if (priorLines == null) return;
        lock (sync)
        {
            contextTail.Clear();
            foreach (var line in priorLines)
            {
                if (!string.IsNullOrWhiteSpace(line.Source) && !string.IsNullOrWhiteSpace(line.Target))
                    contextTail.Add(line);
            }
            TrimContextTailUnsafe();
        }
    }

    public void RecordCompletedBatch(IReadOnlyList<ContextLine>? completedLines)
    {
        if (completedLines == null || completedLines.Count == 0) return;
        var valid = completedLines
            .Where(l => !string.IsNullOrWhiteSpace(l.Source) && !string.IsNullOrWhiteSpace(l.Target))
            .ToList();
        if (valid.Count == 0) return;

        // Build compact trailing pair from the last <= 6 lines, shrinking from the front so even dense 30-line batches fit maxHistoryChars!
        int pairBudget = Math.Max(160, Math.Min(1200, maxHistoryChars));
        var slice = valid.Count <= 6 ? valid : valid[^6..];
        string userSummary = "";
        string assistantJson = "";
        for (int start = 0; start < slice.Count; start++)
        {
            var sub = slice[start..];
            var uEntries = sub.Select((l, i) => new { id = (i + 1).ToString(CultureInfo.InvariantCulture), source = l.Source });
            var aMap = sub.Select((l, i) => (Key: (i + 1).ToString(CultureInfo.InvariantCulture), l.Target))
                .ToDictionary(x => x.Key, x => x.Target, StringComparer.Ordinal);
            string uCand = System.Text.Json.JsonSerializer.Serialize(new { entries = uEntries });
            string aCand = System.Text.Json.JsonSerializer.Serialize(aMap);
            if (uCand.Length + aCand.Length <= pairBudget)
            {
                userSummary = uCand;
                assistantJson = aCand;
                break;
            }
        }
        RecordCompletedTurn(userSummary, assistantJson, valid);
    }

    public void RecordCompletedTurn(string userSummary, string assistantJson, IEnumerable<ContextLine>? completedLines)
    {
        lock (sync)
        {
            if (!string.IsNullOrWhiteSpace(userSummary) && !string.IsNullOrWhiteSpace(assistantJson)
                && userSummary.Length + assistantJson.Length <= maxHistoryChars)
            {
                turns.Add((new ChatTurn("user", userSummary), new ChatTurn("assistant", assistantJson)));
                while (turns.Count > maxTurns || TotalTurnCharsUnsafe() > maxHistoryChars)
                {
                    if (turns.Count == 0) break;
                    turns.RemoveAt(0);
                }
            }

            if (completedLines != null)
            {
                foreach (var line in completedLines)
                {
                    if (!string.IsNullOrWhiteSpace(line.Source) && !string.IsNullOrWhiteSpace(line.Target))
                        contextTail.Add(line);
                }
                TrimContextTailUnsafe();
            }
        }
    }

    public List<ChatTurn> GetHistorySnapshot()
    {
        lock (sync)
        {
            var list = new List<ChatTurn>(turns.Count * 2);
            foreach (var (u, a) in turns)
            {
                list.Add(u);
                list.Add(a);
            }
            return list;
        }
    }

    public List<ContextLine> GetContextTail()
    {
        lock (sync) return [.. contextTail];
    }

    private int TotalTurnCharsUnsafe() =>
        turns.Sum(t => t.User.Content.Length + t.Assistant.Content.Length);

    private void TrimContextTailUnsafe()
    {
        if (contextTail.Count > maxContextLines)
            contextTail.RemoveRange(0, contextTail.Count - maxContextLines);
    }
}

/// <summary>
/// Fast zero-cost local quality guard for machine-translated drafts.
/// Catches leaked mask tokens, unexpected line breaks, untranslated Latin prose, and classic game UI homograph mistranslations.
/// </summary>
public static partial class BotQualityGuard
{
    private static readonly char[] ArabicTokenSeparators = [' ', '\t', '\r', '\n', '.', ':', '!', '؟', '?', '،', ',', ';', '-', '–', '—', '"', '\'', '«', '»', '(', ')', '[', ']'];

    private static readonly HashSet<string> TechnicalUnits = new(StringComparer.OrdinalIgnoreCase)
    {
        "hz", "khz", "mhz", "ghz", "ms", "s", "fps", "px", "db",
        "kb", "mb", "gb", "tb", "kib", "mib", "gib", "bps", "kbps", "mbps", "gbps", "x", "×"
    };

    private static readonly HashSet<string> TechnicalBrandsAndTerms = new(StringComparer.OrdinalIgnoreCase)
    {
        "vulkan", "opengl", "directx", "direct3d", "metal", "steam", "discord", "twitch", "youtube",
        "xbox", "playstation", "dualsense", "dualshock", "nintendo", "nvidia", "amd", "intel",
        "dlss", "fsr", "xess", "srgb", "hdr", "sdr", "v-sync", "vsync", "g-sync", "gsync", "freesync",
        "msaa", "fxaa", "taa", "smaa", "ssao", "hbao", "physx", "havok", "fmod", "wwise",
        "unreal", "unity", "godot", "macos", "windows", "linux", "ios", "android",
        "utf-8", "ascii", "json", "html", "rgb", "rgba", "hsv", "cmyk", "wasd", "qwerty", "azerty", "deck"
    };

    private static readonly string[] EquipmentOrBodySlotHints =
    [
        "armor", "armour", "equip", "gear", "body", "slot", "avatar", "character", "anatomy",
        "wear", "paperdoll", "customization", "cosmetic", "torso", "outfit", "wardrobe", "clothing", "loadout", "inventory"
    ];

    private static readonly HashSet<string> UiSaveCompanionWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "game", "slot", "slots", "data", "file", "files", "changes", "settings", "options",
        "progress", "profile", "exit", "quit", "state", "quick", "auto", "manual", "load", "as", "and", "&", "to", "now", "all"
    };

    [GeneratedRegex(@"^v?\d+(?:\.\d+)+(?:[-+._]?[A-Za-z0-9]+)*$", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex VersionCodePattern();

    [GeneratedRegex(@"^[^\s@]+@[^\s@]+\.[^\s@]+$", RegexOptions.Compiled)]
    private static partial Regex EmailPattern();

    [GeneratedRegex(@"^(?:(?:Ctrl|Alt|Shift|Cmd|Meta|Super|Win)\s*\+\s*)+(?:[A-Za-z0-9]|F(?:1?\d|2[0-4])|Esc|Tab|Space|Enter|Del|Ins|Home|End|PgUp|PgDn|Up|Down|Left|Right|Backspace)$|^(?:F(?:1?\d|2[0-4])|LMB|RMB|MMB|WASD|ESC|TAB|CTRL|ALT|SHIFT|PGUP|PGDN|HOME|END|INS|DEL)$", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex KeybindingPattern();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9+\-./:_]*$", RegexOptions.Compiled)]
    private static partial Regex SingleTechnicalTokenPattern();

    [GeneratedRegex(@"^(?:\d+(?:[.,:/x×-]\d+)*[A-Za-z%]*|[xX×]\d+)$", RegexOptions.Compiled)]
    private static partial Regex NumericMeasurementPattern();

    public static string CheckDraft(string source, string draft, string context = "", string engine = "", string path = "", string locator = "")
    {
        source ??= "";
        draft ??= "";
        if (string.IsNullOrWhiteSpace(draft)) return "";

        // 1. Leaked internal mask token
        if (draft.Contains("__LOCARA_", StringComparison.Ordinal))
            return "تسرّب رمز قناع داخلي في الترجمة.";

        if (string.IsNullOrWhiteSpace(source)) return "";

        // 2. Unexpected line break not present in the source
        if (!source.Contains('\n') && !source.Contains('\r')
            && (draft.Contains('\n') || draft.Contains('\r')))
            return "تحتوي الترجمة على سطر جديد غير موجود في الأصل.";

        string visSrc = UiLengthGuard.CleanVisibleText(source, engine);
        string visTgt = UiLengthGuard.CleanVisibleText(draft, engine);

        // 3. Untranslated foreign text (excluding technical codes, acronyms, versions, URLs, and keybindings)
        if (CountAsciiLetters(visSrc) >= 2
            && !IsTechnicalOrNonTranslatableLatin(visSrc)
            && !ArabicTextEngine.HasArabic(visTgt))
            return "بقيت الترجمة باللغة الأجنبية دون تعريب.";

        // 4. Game UI false-sense homograph guard (short non-dialogue UI labels only)
        string[] srcWords = visSrc.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (srcWords.Length is >= 1 and <= 3)
        {
            string safePath = path ?? "";
            string safeLocator = locator ?? "";
            string safeContext = context ?? "";
            var category = ContentCategoryClassifier.Classify(safePath, safeLocator, safeContext, source, engine);
            if (category != ContentCategory.DialogueAndSubtitles
                && !GameTermMiner.TryExtractSpeaker(source, safeContext, out _)
                && !GameTermMiner.TryExtractSpeaker("", safeLocator, out _)
                && IsUiHomographMistranslation(srcWords, visTgt, category, safePath, safeLocator, safeContext))
                return "ترجمة حرفية خاطئة لمصطلح واجهة شائع.";
        }

        return "";
    }

    private static int CountAsciiLetters(string text)
    {
        int count = 0;
        foreach (char c in text)
        {
            if (c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z'))
                count++;
        }
        return count;
    }

    private static bool IsTechnicalOrNonTranslatableLatin(string visSrc)
    {
        string trimmed = visSrc.Trim();
        if (trimmed.Length == 0) return true;

        if (trimmed.Contains("://", StringComparison.Ordinal)
            || trimmed.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
            || EmailPattern().IsMatch(trimmed))
            return true;

        if (VersionCodePattern().IsMatch(trimmed))
            return true;

        if (KeybindingPattern().IsMatch(trimmed))
            return true;

        if (!trimmed.Contains(' '))
        {
            if (TechnicalBrandsAndTerms.Contains(trimmed))
                return true;

            if (SingleTechnicalTokenPattern().IsMatch(trimmed))
            {
                bool hasDigit = trimmed.Any(char.IsDigit);
                if (hasDigit)
                    return true;

                bool hasLower = trimmed.Any(c => c is >= 'a' and <= 'z');
                if (!hasLower && trimmed.Length <= 6)
                {
                    if (string.Equals(trimmed, "OK", StringComparison.Ordinal) || !GameTermMiner.IsStopword(trimmed))
                        return true;
                }
            }
        }
        else
        {
            string[] parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length is >= 2 and <= 3)
            {
                bool hasDigit = parts.Any(p => p.Any(char.IsDigit));
                if (hasDigit && parts.All(IsTechnicalMeasurementOrAcronymToken))
                    return true;

                if (parts.Length == 2 && parts.All(p => TechnicalBrandsAndTerms.Contains(p) || NumericMeasurementPattern().IsMatch(p)))
                    return true;
            }
        }

        return false;
    }

    private static bool IsTechnicalMeasurementOrAcronymToken(string token)
    {
        if (NumericMeasurementPattern().IsMatch(token)
            || TechnicalUnits.Contains(token)
            || TechnicalBrandsAndTerms.Contains(token)
            || VersionCodePattern().IsMatch(token))
            return true;

        if (!SingleTechnicalTokenPattern().IsMatch(token))
            return false;

        bool hasLower = token.Any(c => c is >= 'a' and <= 'z');
        return !hasLower && token.Length <= 6 && (token.Any(char.IsDigit) || !GameTermMiner.IsStopword(token));
    }

    private static bool IsUiHomographMistranslation(
        string[] srcWords,
        string visTgt,
        ContentCategory category,
        string path,
        string locator,
        string context)
    {
        string normTgt = GlossaryConsistencyChecker.NormalizeArabic(visTgt)
            .Trim(ArabicTokenSeparators);
        if (normTgt.Length == 0) return false;

        if (srcWords.Length == 1 && HasSourceWord(srcWords, "play")
            && (normTgt.Contains("مسرحيه", StringComparison.Ordinal)
                || ContainsArabicWord(normTgt, "يعزف")))
            return true;

        if (HasSourceWord(srcWords, "resume")
            && (normTgt.Contains("سيره ذاتيه", StringComparison.Ordinal)
                || ContainsArabicWord(normTgt, "سيره")
                || ContainsArabicWord(normTgt, "السيره")))
            return true;

        if (srcWords.Length == 1
            && category != ContentCategory.LoreQuestsAndItems
            && !HasEquipmentOrBodySlotHint(path, locator, context))
        {
            if (HasSourceWord(srcWords, "back") && normTgt is "ظهر" or "الظهر")
                return true;

            if (HasSourceWord(srcWords, "chest") && normTgt is "صدر" or "الصدر")
                return true;
        }

        if (HasSourceWord(srcWords, "save")
            && (srcWords.Length == 1 || (category == ContentCategory.UiAndSettings && AreOtherWordsUiSaveCompanions(srcWords, "save")))
            && normTgt.Contains("انقاذ", StringComparison.Ordinal))
            return true;

        if ((HasSourceWord(srcWords, "exit") || HasSourceWord(srcWords, "quit"))
            && normTgt.Contains("استقاله", StringComparison.Ordinal))
            return true;

        if (HasSourceWord(srcWords, "credits")
            && (normTgt.Contains("قروض", StringComparison.Ordinal)
                || normTgt.Contains("ائتمان", StringComparison.Ordinal)))
            return true;

        return false;
    }

    private static bool HasEquipmentOrBodySlotHint(string path, string locator, string context)
    {
        static bool ContainsHint(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            foreach (string hint in EquipmentOrBodySlotHints)
            {
                if (text.Contains(hint, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        return ContainsHint(path) || ContainsHint(locator) || ContainsHint(context);
    }

    private static bool AreOtherWordsUiSaveCompanions(string[] srcWords, string targetWord)
    {
        foreach (string raw in srcWords)
        {
            string cleaned = raw.Trim('.', ':', '!', '?', ',', ';', '-', '–', '—', '"', '\'', '(', ')', '[', ']');
            if (cleaned.Length == 0 || cleaned.Equals(targetWord, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!UiSaveCompanionWords.Contains(cleaned) && !cleaned.All(char.IsDigit))
                return false;
        }
        return true;
    }

    private static bool HasSourceWord(string[] srcWords, string expected)
    {
        foreach (string raw in srcWords)
        {
            string cleaned = raw.Trim('.', ':', '!', '?', ',', ';', '-', '–', '—', '"', '\'', '(', ')', '[', ']');
            if (cleaned.Equals(expected, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool ContainsArabicWord(string normalizedArabic, string expectedWord)
    {
        foreach (string token in normalizedArabic.Split(ArabicTokenSeparators, StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.Equals(expectedWord, StringComparison.Ordinal))
                return true;
        }
        return false;
    }
}

/// <summary>
/// Evaluates whether a translated line in Smart Bot mode can be auto-accepted locally
/// (clean short UI label) or should be routed to the contextual Smart QA Bot.
/// </summary>
public static partial class SmartQaEvaluator
{
    private static readonly SearchValues<char> NarrativePunctuation =
        SearchValues.Create(['?', '!', '؟', ',', '،', '"', '“', '”', '…', ';', '\n', '\r', '\'', '’']);

    [GeneratedRegex(@"\b(?:you|your|yours|yourself|yourselves|i|me|my|mine|he|him|his|she|her|hers|we|us|our|they|them|their)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex EnglishPersonalPronounPattern();

    public static bool NeedsReview(TeamRow row, string draft, IReadOnlyDictionary<string, string>? matchedTerms, string engine = "")
    {
        string src = (row.Source ?? "").Trim();
        string tgt = (draft ?? "").Trim();
        if (src.Length == 0) return false;
        if (tgt.Length == 0) return true;

        string rowPath = row.Path ?? "";
        string rowLocator = row.Locator ?? "";

        // 0. Hard local quality guard always routes defective drafts to QA
        if (BotQualityGuard.CheckDraft(src, tgt, row.Context, engine, rowPath, rowLocator).Length > 0)
            return true;

        string visSrc = UiLengthGuard.CleanVisibleText(src, engine);
        string visTgt = UiLengthGuard.CleanVisibleText(tgt, engine);

        // 1. Any sentence/dialogue length, narrative punctuation, dialogue classification, or personal/address pronoun goes to Smart QA Bot
        if (visSrc.Length > 36
            || src.Contains('\n') || src.Contains('\r')
            || visSrc.AsSpan().IndexOfAny(NarrativePunctuation) >= 0
            || visSrc.EndsWith('.') || visSrc.Contains(". ", StringComparison.Ordinal)
            || visSrc.Contains(": ", StringComparison.Ordinal))
            return true;

        int wordCount = visSrc.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        if (wordCount > 4) return true;

        bool hasSpeaker = GameTermMiner.TryExtractSpeaker(src, row.Context, out _)
            || GameTermMiner.TryExtractSpeaker("", rowLocator, out _);
        string locatorOrId = rowLocator.Length > 0 ? rowLocator : row.Id;
        bool isSingleWordUiLabel = wordCount == 1 && GameTermMiner.IsStopword(visSrc);
        var category = ContentCategoryClassifier.Classify(
            isSingleWordUiLabel ? "" : rowPath,
            locatorOrId,
            row.Context,
            src,
            engine);
        if (category == ContentCategory.DialogueAndSubtitles || hasSpeaker)
            return true;

        if (EnglishPersonalPronounPattern().IsMatch(visSrc))
            return true;

        // 2. If visible source contains Latin letters (after stripping verified placeholders/tags),
        //    auto-skip requires pure Arabic script without leftover Latin words (otherwise let QA Bot verify!)
        bool srcHasLatin = visSrc.Any(c => c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z'));
        bool tgtHasLatin = visTgt.Any(c => c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z'));
        if (srcHasLatin && (!ArabicTextEngine.HasArabic(visTgt) || tgtHasLatin))
            return true;

        // 3. Unusual expansion ratio routes to QA Bot
        int visSrcLen = Math.Max(1, visSrc.Length);
        if (visTgt.Length > Math.Max(24, visSrcLen * 3))
            return true;

        // 4. Verify matched glossary terms (allowing natural Arabic prefixes and hamza/tashkeel/ta-marbuta normalization)
        if (matchedTerms is { Count: > 0 })
        {
            foreach (var (termSrc, termAr) in matchedTerms)
            {
                if (!LiveGlossary.ContainsWholeTerm(visSrc, termSrc, allowEnglishPlurals: false)) continue;
                if (!ContainsArabicTermOrStem(tgt, termAr))
                    return true;
            }
        }

        var lengthEval = UiLengthGuard.Evaluate(src, tgt, row.Context, locator: rowLocator.Length > 0 ? rowLocator : null, engine);
        if (lengthEval.Severity == UiLengthSeverity.Overflow)
            return true;

        return false;
    }

    internal static bool ContainsArabicTermOrStem(string arabicDraft, string expectedArabicTerm)
    {
        if (arabicDraft.Contains(expectedArabicTerm, StringComparison.Ordinal))
            return true;

        string normDraft = GlossaryConsistencyChecker.NormalizeArabic(arabicDraft);
        string normExpected = GlossaryConsistencyChecker.NormalizeArabic(expectedArabicTerm);
        if (normExpected.Length == 0)
            return true;

        if (normDraft.Contains(normExpected, StringComparison.Ordinal))
            return true;

        string[] tokens = normExpected.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (string tok in tokens)
        {
            string stem = tok.StartsWith("ال", StringComparison.Ordinal) && tok.Length >= 4
                ? tok[2..]
                : tok;
            if (stem.Length >= 1 && !normDraft.Contains(stem, StringComparison.Ordinal))
            {
                if (stem.Length >= 3 && stem[^1] == 'ه')
                {
                    string taStem = string.Concat(stem.AsSpan(0, stem.Length - 1), "ت");
                    if (normDraft.Contains(taStem, StringComparison.Ordinal))
                        continue;
                }
                return false;
            }
        }
        return tokens.Length > 0;
    }
}

/// <summary>
/// Thread-safe semantic-scoped live translation memory shared across active bots during a run.
/// Strips volatile row/array indices from context keys while keeping UI vs. speaker dialogue scopes isolated.
/// </summary>
public sealed partial class LiveTranslationMemory
{
    private readonly ConcurrentDictionary<string, (string Target, bool Authoritative)> entries = new(StringComparer.Ordinal);

    [GeneratedRegex(@"^row\s+\d+$", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex PureRowIndexContextPattern();

    [GeneratedRegex(@"^Event\s+(?:/?events/(?<id>\d+)(?:/[^\s]*)?|(?<id>\d+)\s+/?events/\d+(?:/[^\s]*)?)(?<tail>.*)$", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex VerboseRpgEventContextPattern();

    public int Count => entries.Count;

    public static bool CanReuseScope(string scope) =>
        !string.IsNullOrEmpty(scope) && !string.Equals(scope, "dlg|", StringComparison.Ordinal);

    public static string NormalizeSemanticScope(string path, string locator, string context, string engine)
    {
        var category = ContentCategoryClassifier.Classify(path, locator, context, "", engine);
        string cat = category switch
        {
            ContentCategory.UiAndSettings => "ui",
            ContentCategory.DialogueAndSubtitles => "dlg",
            ContentCategory.LoreQuestsAndItems => "lore",
            _ => "gen"
        };

        string sp = GameTermMiner.TryExtractSpeaker("", context, out string extracted)
            || GameTermMiner.TryExtractSpeaker("", locator, out extracted)
            ? extracted.Trim().ToLowerInvariant()
            : "";

        return $"{cat}|{sp}";
    }

    public static string CompactPromptContext(string? context)
    {
        if (string.IsNullOrWhiteSpace(context))
            return "";

        string trimmed = context.Trim();
        if (PureRowIndexContextPattern().IsMatch(trimmed))
            return "";

        var rpgMatch = VerboseRpgEventContextPattern().Match(trimmed);
        if (rpgMatch.Success)
        {
            string id = rpgMatch.Groups["id"].Value;
            string tail = rpgMatch.Groups["tail"].Value;
            return $"Event {id}{tail}".Trim();
        }

        return trimmed;
    }

    public void SeedFromStore(ProjectStore store, string engine)
    {
        ArgumentNullException.ThrowIfNull(store);
        string effectiveEngine = engine ?? "";

        foreach (var unit in store.Units(limit: -1))
        {
            bool isApproved = string.Equals(unit.Status, "approved", StringComparison.Ordinal);
            bool isCleanTranslated = string.Equals(unit.Status, "translated", StringComparison.Ordinal)
                && string.IsNullOrEmpty(unit.Warning);
            if (!isApproved && !isCleanTranslated)
                continue;

            if (string.IsNullOrWhiteSpace(unit.Source) || string.IsNullOrWhiteSpace(unit.Target))
                continue;

            if (Tokens.Validate(unit.Source, unit.Target, effectiveEngine).Length != 0)
                continue;

            if (BotQualityGuard.CheckDraft(unit.Source, unit.Target, unit.Context, effectiveEngine, unit.Path, unit.Locator).Length != 0)
                continue;

            Record(unit.Path, unit.Locator, unit.Source, unit.Context, unit.Target, effectiveEngine, authoritative: isApproved);
        }
    }

    public bool TryGet(string path, string locator, string source, string context, string engine, out string target)
    {
        if (string.IsNullOrEmpty(source))
        {
            target = "";
            return false;
        }

        string scope = NormalizeSemanticScope(path ?? "", locator ?? "", context ?? "", engine ?? "");
        if (!CanReuseScope(scope))
        {
            target = "";
            return false;
        }

        if (entries.TryGetValue(MakeKey(scope, source), out var entry))
        {
            target = entry.Target;
            return true;
        }

        target = "";
        return false;
    }

    public void Record(string path, string locator, string source, string context, string target, string engine, bool authoritative = false)
    {
        if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(target))
            return;
        if (target.Contains("__LOCARA_", StringComparison.Ordinal))
            return;

        string scope = NormalizeSemanticScope(path ?? "", locator ?? "", context ?? "", engine ?? "");
        if (!CanReuseScope(scope))
            return;

        string key = MakeKey(scope, source);
        entries.AddOrUpdate(
            key,
            static (_, arg) => (arg.Target, arg.Authoritative),
            static (_, existing, arg) => arg.Authoritative ? (arg.Target, true) : existing,
            (Target: target, Authoritative: authoritative));
    }

    private static string MakeKey(string scope, string source) => scope + "\0" + source;
}
