using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;
using System.Text;
using System.Text.RegularExpressions;

namespace Locara.Core;

public sealed partial record UnrealArabicDisplayOptions(
    string Mode = UnrealArabicDisplayOptions.ModeLogical,
    bool AnchorUiLeft = false)
{
    public const string ModeLogical = "logical";
    public const string ModeSubtitles = "subtitles";
    public const string ModeAll = "all";

    private static readonly string[] SpeakerNamespaceNames = ["Speaker", "Speakers", "Character", "Characters"];

    private static readonly string[] SubtitleAndSpeakerNamespaceNames =
    [
        "Line", "Lines", "Subtitle", "Subtitles", "Dialogue", "Dialogues",
        "Caption", "Captions", .. SpeakerNamespaceNames
    ];

    private static readonly HashSet<string> UiControlKeyTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "button", "buttons", "btn", "toggle", "enable", "enabled", "disable", "disabled",
        "setting", "settings", "option", "options", "menu", "menus", "tab", "tabs",
        "header", "headers", "heading", "headings", "title", "titles", "label", "labels",
        "lbl", "chk", "sld", "slider", "checkbox", "dropdown", "show", "hide",
        "size", "scale", "opacity", "color", "colour", "font", "background", "speed",
        "mode", "volume", "prompt", "prompts", "tooltip", "tooltips", "category",
        "subcategory", "panel", "screen", "popup", "modal", "confirm", "cancel"
    };

    private static readonly HashSet<string> InlineVoidTagNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "img", "br", "hr", "sprite", "icon", "quad"
    };

    // Matches Unreal RichText tags (<tag ...>, </tag>, <img .../>, and Unreal's bare closing tag </>)
    // without matching ordinary comparisons or spaced brackets such as "< تشغيل >".
    [GeneratedRegex(@"<(?:\/[A-Za-z][A-Za-z0-9_.-]*|\/|[A-Za-z][A-Za-z0-9_.-]*(?:\s+[^<>]*|\s*=[^<>]*)?\/?)>", RegexOptions.CultureInvariant)]
    private static partial Regex RichTextTagPattern();

    [GeneratedRegex(@"^<(?<close>/)?(?<name>[A-Za-z][A-Za-z0-9_.-]*)?(?:[\s=][^<>]*)?(?<self>/)?>$", RegexOptions.CultureInvariant)]
    private static partial Regex SingleTagParsePattern();

    // Matches caret-delimited game tokens (e.g. ^Action^, ^+1^, ^أنقذ^, ^أعلى إحصائية^).
    [GeneratedRegex(@"\^[^^\r\n]+\^", RegexOptions.CultureInvariant)]
    private static partial Regex CaretTokenPattern();

    public static UnrealArabicDisplayOptions Default { get; } = new();

    internal UnrealDisplayGroups? Overrides { get; init; }
    public bool AutoDetect { get; init; }
    public bool AutoDetectActive => AutoDetect && Mode == ModeSubtitles;
    private FrozenSet<string>? Detected { get; init; }
    internal object? DetectionMetadata { get; private init; }

    internal UnrealArabicDisplayOptions WithDetections(IEnumerable<Unit> eligible, IEnumerable<Unit> evidence,
        CancellationToken token)
    {
        if (!AutoDetectActive) return this;
        var matches = UnrealTextDetector.Detect(eligible.Concat(evidence), token);
        var selected = new Dictionary<string, UnrealDetectionKind>(StringComparer.Ordinal);
        foreach (var unit in eligible)
        {
            token.ThrowIfCancellationRequested();
            if (matches.TryGetValue(unit.Id, out var match) && match.Confidence == UnrealDetectionConfidence.High
                && ModeFor(unit.Id) == UnrealDisplayMode.Inherit && ArabicTextEngine.HasArabic(unit.Target))
                selected.Add(unit.Id, match.Kind);
        }
        int calls = selected.Values.Count(kind => kind == UnrealDetectionKind.Call);
        return this with
        {
            Detected = selected.Keys.ToFrozenSet(StringComparer.Ordinal),
            DetectionMetadata = new
            {
                calls, speakers = selected.Count - calls,
                digest = Identity.Hash(JsonSerializer.SerializeToUtf8Bytes(selected.OrderBy(pair => pair.Key, StringComparer.Ordinal)))
            }
        };
    }

    public bool IsDefault => Mode == ModeLogical && !AnchorUiLeft && Overrides is null;

    public UnrealDisplayMode ModeFor(string unitId) => Overrides?.ModeFor(unitId) ?? UnrealDisplayMode.Inherit;

    public static string TableNamespace(Unit unit) =>
        TryExtractTableParts(unit.Locator.AsSpan(), out string ns, out _) ? ns : "";

    public static bool IsSpeaker(Unit unit) =>
        TryExtractTableParts(unit.Locator.AsSpan(), out string ns, out string key)
        && NamespaceMatchesAny(ns, SpeakerNamespaceNames) && !KeyHasUiControlToken(key);

    public static bool IsAutomaticSubtitle(Unit unit)
    {
        var locator = unit.Locator.AsSpan();
        if (IsStructuredTableLocator(locator))
            return IsStructuredSubtitle(locator);

        ContentCategory category = ContentCategoryClassifier.Classify(unit.Path, unit.Locator, unit.Context, unit.Source, "unreal");
        return category == ContentCategory.DialogueAndSubtitles;
    }

    public bool UsesPreShaping => Mode is ModeSubtitles or ModeAll;

    public static UnrealArabicDisplayOptions Parse(string? mode, bool anchorUiLeft = false)
    {
        string normalizedMode = (mode ?? "").Trim().ToLowerInvariant() switch
        {
            ModeSubtitles => ModeSubtitles,
            ModeAll => ModeAll,
            _ => ModeLogical
        };
        return new(normalizedMode, anchorUiLeft);
    }

    internal static bool IsStructuredTableLocator(ReadOnlySpan<char> locator) =>
        locator.StartsWith("locres:", StringComparison.Ordinal)
        || locator.StartsWith("ust:", StringComparison.Ordinal)
        || locator.StartsWith("paklocres:", StringComparison.Ordinal)
        || locator.StartsWith("pakst:", StringComparison.Ordinal);

    internal static bool TryExtractTableParts(ReadOnlySpan<char> locator, out string ns, out string key)
    {
        ns = "";
        key = "";
        bool pakLocres = locator.StartsWith("paklocres:", StringComparison.Ordinal);
        bool pakStringTable = locator.StartsWith("pakst:", StringComparison.Ordinal);
        if ((pakLocres || pakStringTable)
            && !TryReadLocatorPart(locator[(pakLocres ? "paklocres:".Length : "pakst:".Length)..],
                '|', out _, out locator))
            return false;

        string prefix = pakStringTable || (!pakLocres && locator.StartsWith("ust:", StringComparison.Ordinal))
            ? "ust:" : "locres:";
        if (!locator.StartsWith(prefix, StringComparison.Ordinal)
            || !TryReadLocatorPart(locator[prefix.Length..], ':', out var namespacePart, out var keyPart))
            return false;

        ns = namespacePart.ToString();
        key = keyPart.ToString();
        return true;
    }

    private static bool TryReadLocatorPart(
        ReadOnlySpan<char> text, char delimiter, out ReadOnlySpan<char> part, out ReadOnlySpan<char> remainder)
    {
        part = default;
        remainder = default;
        int colon = text.IndexOf(':');
        if (colon <= 0 || !int.TryParse(text[..colon], NumberStyles.None, CultureInfo.InvariantCulture, out int length))
            return false;
        var payload = text[(colon + 1)..];
        if (length >= payload.Length || payload[length] != delimiter)
            return false;

        part = payload[..length];
        remainder = payload[(length + 1)..];
        return true;
    }

    private static bool NamespaceMatchesAny(string ns, string[] names)
    {
        foreach (string name in names)
        {
            if (ns.Equals(name, StringComparison.OrdinalIgnoreCase))
                return true;
            if (ns.Length > name.Length && ns[ns.Length - name.Length - 1] == '.'
                && ns.EndsWith(name, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool IsSubtitlePreviewNamespace(string ns) =>
        ns.Equals("SubtitlePreview", StringComparison.OrdinalIgnoreCase)
        || ns.Equals("SettingsSubtitlePreview", StringComparison.OrdinalIgnoreCase)
        || ns.EndsWith(".SubtitlePreview", StringComparison.OrdinalIgnoreCase);

    internal static bool IsUiControlToken(ReadOnlySpan<char> token) =>
        UiControlKeyTokens.GetAlternateLookup<ReadOnlySpan<char>>().Contains(token);

    internal static bool KeyHasUiControlToken(string key)
    {
        if (string.IsNullOrEmpty(key)) return false;
        int start = 0;
        for (int i = 0; i <= key.Length; i++)
        {
            bool atEnd = i == key.Length;
            bool delimiter = !atEnd && !char.IsLetterOrDigit(key[i]);
            bool camelSplit = !atEnd && i > start && char.IsUpper(key[i]) && char.IsLower(key[i - 1]);
            if (atEnd || delimiter || camelSplit)
            {
                if (i > start && IsUiControlToken(key.AsSpan(start, i - start)))
                    return true;
                start = delimiter ? i + 1 : i;
            }
        }
        return false;
    }

    private static bool IsStructuredSubtitle(ReadOnlySpan<char> locator) =>
        TryExtractTableParts(locator, out string ns, out string key) && ns.Length > 0
        && (IsSubtitlePreviewNamespace(ns)
            || (NamespaceMatchesAny(ns, SubtitleAndSpeakerNamespaceNames) && !KeyHasUiControlToken(key)));

    /// <summary>
    /// Detects text that has already been shaped into Arabic Presentation Forms without unshaped base letters,
    /// guaranteeing idempotency (<c>ShapeUnrealText(ShapeUnrealText(x)) == ShapeUnrealText(x)</c>).
    /// Note: U+0621 (isolated Hamza 'ء') is non-joining and left as U+0621 by ICU u_shapeArabic.
    /// </summary>
    internal static bool IsAlreadyShaped(string text)
    {
        bool hasPresentationForms = false;
        foreach (char c in text)
        {
            if (c is (>= '\u0622' and <= '\u063A') or (>= '\u0641' and <= '\u064A') or (>= '\u0671' and <= '\u06D3'))
                return false;
            if (c is (>= '\uFB50' and <= '\uFDFF') or (>= '\uFE70' and <= '\uFEFC'))
                hasPresentationForms = true;
        }
        return hasPresentationForms;
    }

    private static bool IsLineAlreadyShaped(string line)
    {
        string textOnly = RichTextTagPattern().Replace(line, "");
        return IsAlreadyShaped(textOnly);
    }

    /// <summary>
    /// 3-layer RichText-safe Unreal text transformer:
    /// 1) Parses RichText tags (&lt;tag ...&gt;, &lt;/tag&gt;, &lt;img .../&gt;, bare &lt;/&gt;) and ^...^ tokens separately from text content.
    /// 2) Guards English-only, symbol-only, and per-line already-shaped text (no double shaping).
    /// 3) Applies full-line Arabic shaping + BiDi with stack-aware RichText pair reordering so tags stay 100% verbatim,
    ///    sentence reading order stays true RTL across inline tags, and ZERO automatic '\n' line breaks are injected.
    /// </summary>
    public static string ShapeUnrealText(string text, bool preservePipeCues = true)
    {
        if (string.IsNullOrEmpty(text) || !ArabicTextEngine.HasArabic(text))
            return text;

        PeelOuterTagWrappers(text, out string outerPrefix, out string inner, out string outerSuffix);
        if (string.IsNullOrEmpty(inner) || !ArabicTextEngine.HasArabic(inner))
            return text;

        string shapedInner = ShapeExplicitLines(inner, preservePipeCues);
        return outerPrefix + shapedInner + outerSuffix;
    }

    private static string ShapeExplicitLines(string text, bool preservePipeCues)
    {
        if (!text.Contains('\n'))
            return ShapeSingleLine(text, preservePipeCues);

        var sb = new StringBuilder(text.Length);
        int pos = 0;
        while (pos <= text.Length)
        {
            int nextLf = pos < text.Length ? text.IndexOf('\n', pos) : -1;
            int lineEnd;
            string lineBreak;
            if (nextLf < 0)
            {
                lineEnd = text.Length;
                lineBreak = "";
            }
            else if (nextLf > pos && text[nextLf - 1] == '\r')
            {
                lineEnd = nextLf - 1;
                lineBreak = "\r\n";
            }
            else
            {
                lineEnd = nextLf;
                lineBreak = "\n";
            }

            string line = text[pos..lineEnd];
            sb.Append(ShapeSingleLine(line, preservePipeCues));
            sb.Append(lineBreak);
            if (nextLf < 0) break;
            pos = nextLf + 1;
        }
        return sb.ToString();
    }

    private static string ShapeSingleLine(string line, bool preservePipeCues)
    {
        if (string.IsNullOrEmpty(line) || !ArabicTextEngine.HasArabic(line) || IsLineAlreadyShaped(line))
            return line;

        if (preservePipeCues && line.Contains('|'))
        {
            var segments = SplitByTopLevelPipe(line);
            if (segments.Count > 1)
            {
                for (int i = 0; i < segments.Count; i++)
                    segments[i] = ShapeCueSegment(segments[i]);
                return string.Join('|', segments);
            }
        }
        return ShapeCueSegment(line);
    }

    private static List<string> SplitByTopLevelPipe(string line)
    {
        var tagSpans = new List<(int Start, int End)>();
        foreach (Match m in RichTextTagPattern().Matches(line))
            tagSpans.Add((m.Index, m.Index + m.Length));

        var result = new List<string>();
        int start = 0;
        int tagIdx = 0;
        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] != '|') continue;
            while (tagIdx < tagSpans.Count && tagSpans[tagIdx].End <= i) tagIdx++;
            bool insideTag = tagIdx < tagSpans.Count && i >= tagSpans[tagIdx].Start && i < tagSpans[tagIdx].End;
            if (insideTag) continue;
            result.Add(line[start..i]);
            start = i + 1;
        }
        result.Add(line[start..]);
        return result;
    }

    private static string ShapeCueSegment(string segment)
    {
        if (string.IsNullOrEmpty(segment) || !ArabicTextEngine.HasArabic(segment) || IsLineAlreadyShaped(segment))
            return segment;

        int start = 0;
        while (start < segment.Length && segment[start] == ' ') start++;
        int end = segment.Length;
        while (end > start && segment[end - 1] == ' ') end--;
        if (start >= end) return segment;

        string trimmed = segment[start..end];
        PeelOuterTagWrappers(trimmed, out string outerPrefix, out string core, out string outerSuffix);
        if (string.IsNullOrEmpty(core) || !ArabicTextEngine.HasArabic(core) || IsLineAlreadyShaped(core))
            return segment;

        string shapedCore = ShapeCoreWithRichTextAndCaretTokens(core);
        return segment[..start] + outerPrefix + shapedCore + outerSuffix + segment[end..];
    }

    private static bool TryParseTagInfo(string tagValue, out string name, out bool isClose, out bool isSelfClose, out bool isBareClose)
    {
        name = "";
        isClose = false;
        isSelfClose = false;
        isBareClose = false;
        if (tagValue == "</>")
        {
            isClose = true;
            isBareClose = true;
            return true;
        }
        var m = SingleTagParsePattern().Match(tagValue);
        if (!m.Success) return false;
        isClose = m.Groups["close"].Success;
        name = m.Groups["name"].Value;
        isSelfClose = m.Groups["self"].Success || (!isClose && InlineVoidTagNames.Contains(name));
        isBareClose = isClose && name.Length == 0;
        return name.Length > 0 || isBareClose;
    }

    /// <summary>
    /// Peels matching outer RichText wrapper tag pairs (e.g. &lt;text style="Default_Outline"&gt;...&lt;/&gt;)
    /// only when the opening tag remains open through the very end of the string.
    /// </summary>
    private static void PeelOuterTagWrappers(string text, out string prefix, out string core, out string suffix)
    {
        prefix = "";
        suffix = "";
        core = text;

        while (core.Length > 0 && core[0] == '<')
        {
            var matches = RichTextTagPattern().Matches(core);
            if (matches.Count < 2) break;
            var first = matches[0];
            var last = matches[^1];
            if (first.Index != 0 || last.Index + last.Length != core.Length) break;

            if (!TryParseTagInfo(first.Value, out string openName, out bool openIsClose, out bool openIsSelf, out _)
                || openIsClose || openIsSelf)
                break;
            if (!TryParseTagInfo(last.Value, out string closeName, out bool closeIsClose, out _, out bool closeIsBare)
                || !closeIsClose)
                break;
            if (!closeIsBare && !closeName.Equals(openName, StringComparison.OrdinalIgnoreCase))
                break;

            // Ensure the first opening tag never closes before the final closing tag.
            var stack = new Stack<string>();
            stack.Push(openName);
            bool wrapsEntireString = true;
            for (int i = 1; i < matches.Count - 1; i++)
            {
                if (!TryParseTagInfo(matches[i].Value, out string n, out bool isC, out bool isS, out bool isB))
                    continue;
                if (isS) continue;
                if (!isC)
                {
                    stack.Push(n);
                }
                else
                {
                    if (stack.Count == 0) { wrapsEntireString = false; break; }
                    if (isB || stack.Peek().Equals(n, StringComparison.OrdinalIgnoreCase))
                        stack.Pop();
                    if (stack.Count == 0) { wrapsEntireString = false; break; }
                }
            }
            if (!wrapsEntireString || stack.Count != 1)
                break;

            prefix += first.Value;
            suffix = last.Value + suffix;
            core = core[first.Length..^last.Length];
        }
    }

    private static string ShapeCoreWithRichTextAndCaretTokens(string core)
    {
        string prefix = "LOCARAUET";
        while (core.Contains(prefix, StringComparison.Ordinal)) prefix += "X";

        var restorations = new Dictionary<string, string>(StringComparer.Ordinal);
        var openStack = new Stack<(string Key, string Name)>();
        var pairs = new List<(string OpenKey, string CloseKey)>();
        var unmatchedClose = new List<string>();
        int nextIndex = 0;

        string NextWrappedKey(string restorationValue, out string rawKey)
        {
            rawKey = prefix + EncodeLtrIndex(nextIndex++) + "END";
            restorations[rawKey] = restorationValue;
            // Temporarily bracket each placeholder with RLM (U+200F) so UAX #9 keeps adjacent tag/caret
            // placeholders as independent RTL-ordered runs rather than merging them across spaces into one LTR run.
            return "\u200F" + rawKey + "\u200F";
        }

        // Step 1: Parse RichText tags vs text content nodes; mask caret tokens ONLY inside text content nodes.
        var tagMatches = RichTextTagPattern().Matches(core);
        var maskedBuilder = new StringBuilder(core.Length + 32);

        void AppendMaskedTextNode(string textNode)
        {
            if (textNode.Length == 0) return;
            string replaced = CaretTokenPattern().Replace(textNode, match =>
            {
                string inner = match.Value[1..^1];
                string restored = ArabicTextEngine.HasArabic(inner) && !IsAlreadyShaped(inner)
                    ? "^" + ArabicTextEngine.Shape(inner, maxVisibleCharsPerLine: 0) + "^"
                    : match.Value;
                return NextWrappedKey(restored, out _);
            });
            maskedBuilder.Append(replaced);
        }

        int cursor = 0;
        foreach (Match tag in tagMatches)
        {
            if (tag.Index > cursor)
                AppendMaskedTextNode(core[cursor..tag.Index]);

            string wrapped = NextWrappedKey(tag.Value, out string rawKey);
            maskedBuilder.Append(wrapped);

            if (TryParseTagInfo(tag.Value, out string tagName, out bool isClose, out bool isSelfClose, out bool isBareClose) && !isSelfClose)
            {
                if (!isClose)
                {
                    openStack.Push((rawKey, tagName));
                }
                else if (openStack.Count > 0 && (isBareClose || openStack.Peek().Name.Equals(tagName, StringComparison.OrdinalIgnoreCase)))
                {
                    var open = openStack.Pop();
                    pairs.Add((open.Key, rawKey));
                }
                else
                {
                    unmatchedClose.Add(rawKey);
                }
            }

            cursor = tag.Index + tag.Length;
        }
        if (cursor < core.Length)
            AppendMaskedTextNode(core[cursor..]);

        string masked = maskedBuilder.ToString();

        // Step 2: Run full-line Arabic shaping + BiDi with ZERO automatic line wrapping.
        string reordered = ArabicTextEngine.Shape(masked, maxVisibleCharsPerLine: 0);

        // Step 3: Stack-aware open/close pair swap so every <tag ...> opens before its matching </tag> or </>.
        if (pairs.Count > 0 || openStack.Count > 0 || unmatchedClose.Count > 0)
            reordered = FixReversedRichTextPairs(masked, reordered, pairs, openStack, unmatchedClose);

        // Step 4: Restore every RichText tag (100% verbatim) and every caret token (removing temporary RLM brackets).
        foreach (var (rawKey, original) in restorations)
        {
            string wrappedKey = "\u200F" + rawKey + "\u200F";
            if (reordered.Contains(wrappedKey, StringComparison.Ordinal))
                reordered = reordered.Replace(wrappedKey, original, StringComparison.Ordinal);
            else
                reordered = reordered.Replace(rawKey, original, StringComparison.Ordinal);
        }

        return reordered;
    }

    private static string FixReversedRichTextPairs(
        string masked,
        string reordered,
        List<(string OpenKey, string CloseKey)> pairs,
        Stack<(string Key, string Name)> unmatchedOpen,
        List<string> unmatchedClose)
    {
        foreach (var (openKey, closeKey) in pairs)
        {
            int openPos = reordered.IndexOf(openKey, StringComparison.Ordinal);
            int closePos = reordered.IndexOf(closeKey, StringComparison.Ordinal);
            if (openPos >= 0 && closePos >= 0 && closePos < openPos)
            {
                const string swapMarker = "LOCARAUETSWAPMARKER";
                reordered = reordered.Replace(openKey, swapMarker, StringComparison.Ordinal)
                    .Replace(closeKey, openKey, StringComparison.Ordinal)
                    .Replace(swapMarker, closeKey, StringComparison.Ordinal);
            }
        }

        if (pairs.Count >= 2)
        {
            for (int pass = 0; pass < pairs.Count; pass++)
            {
                bool swapped = false;
                for (int i = 0; i < pairs.Count; i++)
                {
                    for (int j = i + 1; j < pairs.Count; j++)
                    {
                        var (o1, c1) = pairs[i];
                        var (o2, c2) = pairs[j];
                        int op1 = reordered.IndexOf(o1, StringComparison.Ordinal);
                        int cp1 = reordered.IndexOf(c1, StringComparison.Ordinal);
                        int op2 = reordered.IndexOf(o2, StringComparison.Ordinal);
                        int cp2 = reordered.IndexOf(c2, StringComparison.Ordinal);
                        if (op1 < 0 || cp1 < 0 || op2 < 0 || cp2 < 0) continue;

                        if (op1 < op2 && cp1 < cp2 && op2 < cp1)
                        {
                            // Crossed nesting: swap the two closes so nesting stays well-formed.
                            const string swapMarker = "LOCARAUETSWAPMARKER";
                            reordered = reordered.Replace(c1, swapMarker, StringComparison.Ordinal)
                                .Replace(c2, c1, StringComparison.Ordinal)
                                .Replace(swapMarker, c2, StringComparison.Ordinal);
                            swapped = true;
                        }
                        else if (op2 < op1 && cp2 < cp1 && op1 < cp2)
                        {
                            const string swapMarker = "LOCARAUETSWAPMARKER";
                            reordered = reordered.Replace(c2, swapMarker, StringComparison.Ordinal)
                                .Replace(c1, c2, StringComparison.Ordinal)
                                .Replace(swapMarker, c1, StringComparison.Ordinal);
                            swapped = true;
                        }
                    }
                }
                if (!swapped) break;
            }
        }

        while (unmatchedOpen.Count > 0)
        {
            var (openKey, _) = unmatchedOpen.Pop();
            string wrapped = "\u200F" + openKey + "\u200F";
            if (masked.StartsWith(wrapped, StringComparison.Ordinal) && reordered.EndsWith(wrapped, StringComparison.Ordinal))
                reordered = wrapped + reordered[..^wrapped.Length];
        }
        foreach (string closeKey in unmatchedClose)
        {
            string wrapped = "\u200F" + closeKey + "\u200F";
            if (masked.EndsWith(wrapped, StringComparison.Ordinal) && reordered.StartsWith(wrapped, StringComparison.Ordinal))
                reordered = reordered[wrapped.Length..] + wrapped;
        }
        return reordered;
    }

    private static string EncodeLtrIndex(int index)
    {
        char[] chars =
        [
            (char)('A' + ((index / 676) % 26)),
            (char)('A' + ((index / 26) % 26)),
            (char)('A' + (index % 26))
        ];
        return new string(chars);
    }

    public string TransformUnit(Unit unit, string target)
    {
        if (IsDefault || string.IsNullOrEmpty(target) || !ArabicTextEngine.HasArabic(target))
            return target;

        switch (ModeFor(unit.Id))
        {
            case UnrealDisplayMode.Logical:
                return target;
            case UnrealDisplayMode.Shape:
                return ShapeUnrealText(target, preservePipeCues: true);
            case UnrealDisplayMode.AnchorLeft:
                return AnchorLogicalText(target);
        }

        if (Mode == ModeAll || (Mode == ModeSubtitles && (IsAutomaticSubtitle(unit) || (AutoDetect && Detected?.Contains(unit.Id) == true))))
            return ShapeUnrealText(target, preservePipeCues: true);

        return AnchorUiLeft ? AnchorLogicalText(target) : target;
    }

    private static string AnchorLogicalText(string text)
    {
        PeelOuterTagWrappers(text, out string prefix, out string core, out string suffix);
        var result = new StringBuilder(text.Length);
        result.Append(prefix);
        var tag = RichTextTagPattern().Match(core);
        int start = 0;
        int newline = core.IndexOf('\n');
        while (newline >= 0)
        {
            while (tag.Success && tag.Index + tag.Length <= newline)
                tag = tag.NextMatch();
            if (tag.Success && tag.Index <= newline)
            {
                // A newline in a tag attribute belongs to the tag, not to the visible text.
                newline = core.IndexOf('\n', tag.Index + tag.Length);
                continue;
            }

            int end = newline > start && core[newline - 1] == '\r' ? newline - 1 : newline;
            result.Append(AnchorLogicalLine(core[start..end]));
            result.Append(core.AsSpan(end, newline + 1 - end));
            start = newline + 1;
            newline = core.IndexOf('\n', start);
        }
        result.Append(AnchorLogicalLine(core[start..]));
        result.Append(suffix);
        return result.ToString();
    }

    private static string AnchorLogicalLine(string line)
    {
        string visible = RichTextTagPattern().Replace(line, "");
        if (line.StartsWith('\u200E') || visible.StartsWith('\u200E')
            || !ArabicTextEngine.HasArabic(visible) || IsAlreadyShaped(visible))
            return line;

        PeelOuterTagWrappers(line, out string prefix, out string core, out string suffix);
        return prefix + "\u200E\u2067" + core + "\u2069" + suffix;
    }

    internal string DescribeArabicSummary()
    {
        string modeSummary = Mode switch
        {
            ModeSubtitles => "تشكيل الحوارات والمتحدثين فقط",
            ModeAll => "تشكيل جميع النصوص",
            _ => ""
        };
        string anchorSummary = !AnchorUiLeft ? "" : Mode == ModeAll
            ? "تثبيت المحاذاة لليسار غير نشط مع تشكيل جميع النصوص"
            : "تثبيت محاذاة نصوص الواجهة لليسار";
        string overrideSummary = Overrides is { Count: var count } ? $"عرض مخصّص لـ {count} من النصوص" : "";
        string detectionSummary = Detected is null ? "" : $"اكتشاف تلقائي للمكالمات والأسماء ({Detected.Count})";
        return string.Join("، ", new[] { modeSummary, anchorSummary, overrideSummary, detectionSummary }.Where(summary => summary.Length > 0));
    }
}
