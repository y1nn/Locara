using System.Buffers;
using System.Text;

namespace Locara.Core;

[Flags]
public enum ContentCategory
{
    None = 0,
    DialogueAndSubtitles = 1 << 0,
    UiAndSettings = 1 << 1,
    LoreQuestsAndItems = 1 << 2,
    GeneralOther = 1 << 3,
    All = DialogueAndSubtitles | UiAndSettings | LoreQuestsAndItems | GeneralOther
}

public sealed record ContentCategoryCounts(
    int Total,
    int DialogueAndSubtitles,
    int UiAndSettings,
    int LoreQuestsAndItems,
    int GeneralOther);

/// <summary>
/// Zero-token, O(1)-per-unit multi-signal local classifier that groups game text units
/// into high-level translation categories (Dialogue &amp; Subtitles, UI &amp; Settings,
/// Lore / Quests / Items, and General / Other).
/// </summary>
public static class ContentCategoryClassifier
{
    private static readonly SearchValues<char> TokenDelimiters =
        SearchValues.Create("/\\._-: []|,;()#!~");

    private static readonly HashSet<string> ExplicitDialogueTokens = new(StringComparer.Ordinal)
    {
        "dialogue", "dialogues", "subtitle", "subtitles", "caption", "captions",
        "cutscene", "cutscenes", "cinematic", "cinematics", "conversation", "conversations",
        "convo", "narrator", "narrators", "narration", "monologue", "monologues",
        "banter", "bark", "barks", "chatter", "speech", "voice", "vo"
    };

    private static readonly HashSet<string> GeneralDialogueTokens = new(StringComparer.Ordinal)
    {
        "dialog", "dialogs", "dlg", "sub", "subs", "conv", "talk", "story", "radio", "npc", "npcs"
    };

    private static readonly HashSet<string> ExplicitUiSettingsTokens = new(StringComparer.Ordinal)
    {
        "menu", "menus", "mainmenu", "pause", "setting", "settings", "option", "options",
        "opt", "cfg", "hud", "control", "controls", "graphics", "video", "audio", "sound",
        "display", "resolution", "fullscreen", "windowed", "vsync", "gamma", "sensitivity",
        "keybind", "keybinds", "hotkey", "hotkeys", "saveslot", "saveslots", "lobby", "credits"
    };

    private static readonly HashSet<string> SettingsOverrideTokens = new(StringComparer.Ordinal)
    {
        "setting", "settings", "option", "options", "opt", "cfg", "config", "accessibility",
        "audio", "sound", "graphics", "video", "display", "resolution", "fullscreen", "windowed",
        "vsync", "gamma", "sensitivity", "control", "controls", "keybind", "keybinds",
        "hotkey", "hotkeys", "volume", "chk", "sld",
        "size", "toggle", "enabled", "enable", "disable", "disabled", "speed", "skip",
        "mode", "show", "hide", "opacity", "scale", "color", "colour", "font",
        "background", "prompt", "prompts", "interact"
    };

    private static readonly HashSet<string> ShortUiWidgetLeafTokens = new(StringComparer.Ordinal)
    {
        "button", "buttons", "btn", "tab", "tabs", "header", "headers", "heading", "headings",
        "setting", "settings", "hotkey", "hotkeys", "confirm", "cancel",
        "lbl", "chk", "sld", "toggle", "prompt", "prompts", "volume"
    };

    private static readonly HashSet<string> GeneralUiTokens = new(StringComparer.Ordinal)
    {
        "ui", "gui", "btn", "button", "buttons", "tab", "tabs", "header", "headers",
        "heading", "headings", "title", "titles", "label", "labels", "lbl", "chk", "sld",
        "popup", "popups", "modal", "modals", "confirm", "cancel", "binding", "bindings",
        "input", "inputs", "loading", "quit", "exit", "screen", "screens", "widget", "widgets",
        "tooltip", "tooltips", "prompt", "prompts", "toast", "banner", "alert", "alerts",
        "error", "errors", "warning", "warnings", "nav", "footer", "sidebar", "system"
    };

    private static readonly HashSet<string> UiDialogContextTokens = new(StringComparer.Ordinal)
    {
        "ui", "gui", "modal", "modals", "popup", "popups", "confirm", "cancel",
        "btn", "button", "buttons", "alert", "alerts", "error", "errors",
        "warning", "warnings", "header", "heading", "title", "box", "window"
    };

    private static readonly HashSet<string> SubCompoundUiFollowers = new(StringComparer.Ordinal)
    {
        "menu", "menus", "tab", "tabs", "header", "headers", "heading", "headings",
        "title", "titles", "option", "options", "setting", "settings", "screen", "screens",
        "panel", "category", "item", "items", "quest", "quests", "section", "label"
    };

    private static readonly HashSet<string> ExplicitLoreTokens = new(StringComparer.Ordinal)
    {
        "tutorial", "tutorials", "tut", "quest", "quests", "qst", "item", "items", "itm",
        "lore", "codex", "weapon", "weapons", "wpn", "armor", "armour", "armors", "armours",
        "skill", "skills", "ability", "abilities", "achievement", "achievements", "ach",
        "trophy", "trophies", "mission", "missions", "objective", "objectives",
        "journal", "diary", "encyclopedia", "bestiary", "glossary",
        "perk", "perks", "talent", "talents", "spell", "spells",
        "craft", "crafting", "recipe", "recipes", "inventory", "inv", "equipment", "gear",
        "consumable", "consumables", "bio", "biography", "biographies", "flavor", "flavour"
    };

    private static readonly HashSet<string> GeneralLoreTokens = new(StringComparer.Ordinal)
    {
        "book", "books", "note", "notes", "letter", "letters", "document", "documents",
        "log", "logs", "ammo", "upgrade", "upgrades", "shop", "store", "vendor", "vendors",
        "loot", "tip", "tips", "hint", "hints", "help", "guide", "guides",
        "stat", "stats", "description", "descriptions", "desc", "career",
        "vehicle", "vehicles", "location", "locations", "region", "regions", "zone", "zones",
        "enemy", "enemies", "boss", "bosses", "faction", "factions",
        "buff", "buffs", "debuff", "debuffs"
    };

    private static readonly HashSet<string> NonSpeakerPrefixLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        "note", "tip", "hint", "warning", "error", "alert", "info", "notice", "status",
        "version", "ver", "level", "lvl", "score", "time", "date", "fps", "ping",
        "hp", "mp", "xp", "exp", "atk", "def", "spd", "dmg", "dps", "cost", "price",
        "volume", "master", "music", "sfx", "audio", "video", "graphics", "resolution",
        "quality", "language", "region", "server", "player", "key", "hotkey", "control",
        "controls", "objective", "quest", "mission", "reward", "requires", "required",
        "effect", "duration", "cooldown", "range", "damage", "armor", "weight", "type",
        "category", "class", "slot", "quantity", "amount", "count", "total", "remaining"
    };

    private static readonly HashSet<string> ConversationalWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "i", "i'm", "i've", "i'll", "i'd", "me", "my", "mine", "myself",
        "we", "we're", "we've", "we'll", "we'd", "us", "our", "ours", "ourselves",
        "you", "you're", "you've", "you'll", "you'd", "your", "yours", "yourself", "yourselves",
        "hey", "hello", "hi", "please", "sorry", "thanks", "thank",
        "let's", "don't", "can't", "won't", "didn't", "isn't", "aren't", "wasn't", "weren't",
        "haven't", "hasn't", "couldn't", "wouldn't", "shouldn't",
        "that's", "there's", "here's", "what's", "who's", "he's", "she's",
        "they're", "they've", "they'll"
    };

    private static readonly string[] UiPromptPhrases =
    [
        "please wait", "try again", "press any key", "press any button",
        "click to continue", "tap to continue", "will be lost", "cannot be undone",
        "can't be undone", "restart required", "reboot required", "update required",
        "update available", "access denied", "permission denied", "out of memory",
        "disk full", "storage full", "inventory full", "connection lost",
        "connection failed", "network error", "server error", "invalid input",
        "invalid password", "invalid code", "save and quit", "save and exit",
        "return to menu", "return to title", "return to desktop",
        "exit to desktop", "exit to menu", "exit to title",
        "quit to desktop", "quit to menu", "quit to title"
    ];

    private static readonly HashSet<string> UiPromptUnambiguousTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "settings", "setting", "options", "option", "desktop", "keybind", "keybinds",
        "hotkey", "hotkeys", "fullscreen", "resolution", "graphics", "subtitles", "subtitle",
        "cutscene", "cutscenes", "tutorial", "tutorials", "lobby", "server", "servers",
        "controller", "gamepad", "keyboard", "autosave", "checkpoint", "username", "password",
        "clipboard", "uninstall", "reboot", "disconnected", "corrupted", "unsaved",
        "overwrite", "discard", "config", "configuration", "saveslot", "defaults",
        "error", "warning"
    };

    private static readonly HashSet<string> UiPromptActionVerbs = new(StringComparer.OrdinalIgnoreCase)
    {
        "quit", "exit", "delete", "erase", "remove", "clear", "overwrite", "reset",
        "apply", "discard", "revert", "save", "load", "restart", "reboot", "skip",
        "cancel", "confirm", "enable", "disable", "toggle", "retry", "reconnect",
        "disconnect", "install", "uninstall", "update", "download", "upload",
        "export", "import", "leave", "close", "resume"
    };

    private static readonly HashSet<string> UiPromptTargetNouns = new(StringComparer.OrdinalIgnoreCase)
    {
        "game", "app", "application", "file", "files", "save", "saves", "slot", "slots",
        "profile", "profiles", "changes", "progress", "data", "menu", "title", "desktop",
        "controls", "bindings", "audio", "video", "sound", "volume", "level", "stage",
        "match", "session", "account", "character", "project", "workspace", "document",
        "cache", "history", "intro", "selection", "connection", "network", "download",
        "update", "install"
    };

    private static readonly HashSet<string> UiPromptStatusWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "required", "failed", "saved", "applied", "deleted", "loaded", "cancelled",
        "canceled", "complete", "completed", "disconnected", "available"
    };

    public static ContentCategory Classify(
        string? path,
        string? locator,
        string? context,
        string? source,
        string engine = "")
    {
        if (IsRpgMakerEventCommand(locator, context))
            return ContentCategory.DialogueAndSubtitles;

        string rawSource = source ?? "";
        string cleanSource = UiLengthGuard.CleanVisibleText(rawSource, engine);
        bool isMultiLine = rawSource.Contains('\n', StringComparison.Ordinal)
            || rawSource.Contains('\r', StringComparison.Ordinal);
        int wordCount = CountWords(cleanSource);
        bool isShortLabel = !isMultiLine
            && wordCount <= 3
            && !EndsWithSentencePunctuation(cleanSource);
        bool isShortControlLabel = !isMultiLine
            && wordCount <= 5
            && !EndsWithSentencePunctuation(cleanSource);

        var pathTokens = TokenizeMetadata(path);
        var locatorTokens = TokenizeMetadata(locator);
        var contextTokens = TokenizeMetadata(context);
        var leafTokens = TokenizeMetadata(FieldSemantics.ExtractLeafKey(locator));

        bool leafIsShortUiWidget = isShortLabel && HasAnyToken(leafTokens, ShortUiWidgetLeafTokens);

        var signals = new SignalAccumulator();
        AccumulateTokens(pathTokens, weightBonus: 0, ref signals);
        AccumulateTokens(locatorTokens, weightBonus: 1, ref signals);
        AccumulateTokens(contextTokens, weightBonus: 1, ref signals);

        // Disambiguate UI dialog boxes (e.g. "ui/confirm_dialog/btn_ok", "ui/confirm_dlg/btn_ok") from narrative dialogue.
        if (signals.HasDialogToken && !signals.HasExplicitDialogue && signals.HasUiDialogContext && !signals.HasNonDialogDialogue)
        {
            signals.DialogueScore = Math.Max(0, signals.DialogueScore - signals.DialogTokenScore);
        }

        if (signals.DialogueScore > 0 || signals.UiScore > 0 || signals.LoreScore > 0)
        {
            // Short UI/settings controls and HUD prompts referencing dialogue/subtitle/story features
            // (e.g. "settings/audio/voice_volume", "options/subtitle_size", "ui/show_subtitles", "ui/skip_cutscene", "hud/prompt_talk")
            if (signals.HasSettingsOverride
                && isShortControlLabel
                && (signals.HasExplicitUiSettings || leafIsShortUiWidget || (!signals.HasExplicitLore && signals.UiScore > 0)))
            {
                return ContentCategory.UiAndSettings;
            }

            if (signals.HasExplicitDialogue)
                return ContentCategory.DialogueAndSubtitles;

            if (signals.HasExplicitLore)
            {
                if (leafIsShortUiWidget)
                    return ContentCategory.UiAndSettings;

                if (signals.HasExplicitUiSettings && isShortLabel && signals.HasSettingsOverride)
                    return ContentCategory.UiAndSettings;

                return ContentCategory.LoreQuestsAndItems;
            }

            if (signals.HasExplicitUiSettings)
                return ContentCategory.UiAndSettings;

            if (signals.DialogueScore > signals.LoreScore && signals.DialogueScore > signals.UiScore)
                return ContentCategory.DialogueAndSubtitles;

            if (signals.LoreScore > signals.DialogueScore && signals.LoreScore > signals.UiScore)
                return leafIsShortUiWidget ? ContentCategory.UiAndSettings : ContentCategory.LoreQuestsAndItems;

            if (signals.UiScore > signals.DialogueScore && signals.UiScore > signals.LoreScore)
                return ContentCategory.UiAndSettings;

            if (leafIsShortUiWidget)
                return ContentCategory.UiAndSettings;

            if (signals.DialogueScore >= signals.LoreScore && signals.DialogueScore >= signals.UiScore)
                return ContentCategory.DialogueAndSubtitles;

            return signals.LoreScore >= signals.UiScore
                ? ContentCategory.LoreQuestsAndItems
                : ContentCategory.UiAndSettings;
        }

        // Ren'Py dialogue blocks carry speaker/block metadata rather than explicit "dialogue" tokens.
        if (string.Equals(engine, "renpy", StringComparison.OrdinalIgnoreCase)
            && !(locator?.StartsWith("string:", StringComparison.OrdinalIgnoreCase) ?? false))
        {
            return ContentCategory.DialogueAndSubtitles;
        }

        return ClassifyByTextShape(cleanSource, isMultiLine, wordCount);
    }

    public static ContentCategory ClassifyUnit(Unit unit, string engine = "")
    {
        ArgumentNullException.ThrowIfNull(unit);
        return Classify(unit.Path, unit.Locator, unit.Context, unit.Source, engine);
    }

    public static ContentCategoryCounts Count(IEnumerable<Unit> units, string engine = "")
    {
        ArgumentNullException.ThrowIfNull(units);

        int total = 0;
        int dialogue = 0;
        int ui = 0;
        int lore = 0;
        int general = 0;

        foreach (Unit unit in units)
        {
            total++;
            switch (ClassifyUnit(unit, engine))
            {
                case ContentCategory.DialogueAndSubtitles:
                    dialogue++;
                    break;
                case ContentCategory.UiAndSettings:
                    ui++;
                    break;
                case ContentCategory.LoreQuestsAndItems:
                    lore++;
                    break;
                default:
                    general++;
                    break;
            }
        }

        return new ContentCategoryCounts(total, dialogue, ui, lore, general);
    }

    public static List<Unit> Filter(IEnumerable<Unit> units, ContentCategory mask, string engine = "")
    {
        ArgumentNullException.ThrowIfNull(units);

        ContentCategory effective = mask & ContentCategory.All;
        if (effective == ContentCategory.None)
            return [];

        if (effective == ContentCategory.All)
            return [.. units];

        var result = new List<Unit>();
        foreach (Unit unit in units)
        {
            if ((ClassifyUnit(unit, engine) & effective) != ContentCategory.None)
                result.Add(unit);
        }

        return result;
    }

    public static string SerializeMask(ContentCategory mask)
    {
        ContentCategory effective = mask & ContentCategory.All;
        if (effective == ContentCategory.All)
            return "all";

        var keys = new List<string>(4);
        if ((effective & ContentCategory.DialogueAndSubtitles) != ContentCategory.None)
            keys.Add("dialogue");
        if ((effective & ContentCategory.UiAndSettings) != ContentCategory.None)
            keys.Add("ui");
        if ((effective & ContentCategory.LoreQuestsAndItems) != ContentCategory.None)
            keys.Add("lore");
        if ((effective & ContentCategory.GeneralOther) != ContentCategory.None)
            keys.Add("general");

        return string.Join(',', keys);
    }

    public static ContentCategory ParseMask(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return ContentCategory.All;

        string trimmed = raw.Trim();
        if (string.Equals(trimmed, "all", StringComparison.OrdinalIgnoreCase))
            return ContentCategory.All;

        ContentCategory result = ContentCategory.None;
        foreach (string part in trimmed.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (string.Equals(part, "all", StringComparison.OrdinalIgnoreCase))
                return ContentCategory.All;

            if (string.Equals(part, "dialogue", StringComparison.OrdinalIgnoreCase))
                result |= ContentCategory.DialogueAndSubtitles;
            else if (string.Equals(part, "ui", StringComparison.OrdinalIgnoreCase))
                result |= ContentCategory.UiAndSettings;
            else if (string.Equals(part, "lore", StringComparison.OrdinalIgnoreCase))
                result |= ContentCategory.LoreQuestsAndItems;
            else if (string.Equals(part, "general", StringComparison.OrdinalIgnoreCase))
                result |= ContentCategory.GeneralOther;
        }

        return result == ContentCategory.None ? ContentCategory.All : result;
    }

    public static string GetArabicLabel(ContentCategory category) => category switch
    {
        ContentCategory.DialogueAndSubtitles => "القصة والحوارات والترجمة السفلية",
        ContentCategory.UiAndSettings => "القوائم والإعدادات والواجهة",
        ContentCategory.LoreQuestsAndItems => "المهام والعناصر والموسوعة والتلميحات",
        ContentCategory.GeneralOther => "نصوص عامة أخرى",
        ContentCategory.All => "جميع الفئات",
        _ => "نصوص عامة أخرى"
    };

    public static string GetShortArabicLabel(ContentCategory category) => category switch
    {
        ContentCategory.DialogueAndSubtitles => "القصة والحوارات",
        ContentCategory.UiAndSettings => "الواجهة والإعدادات",
        ContentCategory.LoreQuestsAndItems => "المهام والعناصر",
        ContentCategory.GeneralOther => "عام",
        ContentCategory.All => "الكل",
        _ => "عام"
    };

    private static bool IsRpgMakerEventCommand(string? locator, string? context)
    {
        if (string.IsNullOrEmpty(context) || !context.StartsWith("Event ", StringComparison.Ordinal))
            return false;

        if (string.IsNullOrEmpty(locator))
            return false;

        if (locator.EndsWith("/parameters/0", StringComparison.Ordinal)
            || locator.EndsWith("/parameters/1", StringComparison.Ordinal))
        {
            return true;
        }

        int choiceIdx = locator.LastIndexOf("/parameters/0/", StringComparison.Ordinal);
        if (choiceIdx >= 0)
            return true;

        return locator.Contains("choice", StringComparison.OrdinalIgnoreCase);
    }

    private static List<string> TokenizeMetadata(string? raw)
    {
        var tokens = new List<string>();
        if (string.IsNullOrWhiteSpace(raw))
            return tokens;

        ReadOnlySpan<char> span = raw.AsSpan();
        int i = 0;
        while (i < span.Length)
        {
            int nextDelim = span[i..].IndexOfAny(TokenDelimiters);
            ReadOnlySpan<char> segment = nextDelim < 0 ? span[i..] : span.Slice(i, nextDelim);
            if (!segment.IsEmpty)
                EmitSegmentTokens(segment, tokens);

            if (nextDelim < 0)
                break;

            i += nextDelim + 1;
        }

        return tokens;
    }

    private static void EmitSegmentTokens(ReadOnlySpan<char> segment, List<string> tokens)
    {
        int start = 0;
        int subTokenCount = 0;
        bool allLetters = true;

        for (int i = 0; i < segment.Length; i++)
        {
            if (!char.IsLetter(segment[i]))
                allLetters = false;

            if (i == start)
                continue;

            char prev = segment[i - 1];
            char curr = segment[i];
            bool split =
                (char.IsLower(prev) && char.IsUpper(curr))
                || (char.IsUpper(prev) && char.IsUpper(curr) && i + 1 < segment.Length && char.IsLower(segment[i + 1]))
                || (char.IsLetter(prev) && char.IsDigit(curr))
                || (char.IsDigit(prev) && char.IsLetter(curr));

            if (split)
            {
                AddNormalizedToken(segment[start..i], tokens);
                subTokenCount++;
                start = i;
            }
        }

        AddNormalizedToken(segment[start..], tokens);
        subTokenCount++;

        // Preserve compound camelCase forms (e.g. "mainMenu" -> "mainmenu", "saveSlot" -> "saveslot")
        if (subTokenCount > 1 && allLetters)
            AddNormalizedToken(segment, tokens);
    }

    private static void AddNormalizedToken(ReadOnlySpan<char> piece, List<string> tokens)
    {
        if (piece.Length < 2)
            return;

        bool hasLetter = false;
        foreach (char c in piece)
        {
            if (char.IsLetter(c))
            {
                hasLetter = true;
                break;
            }
        }

        if (!hasLetter)
            return;

        var sb = new StringBuilder(piece.Length);
        foreach (char c in piece)
            sb.Append(char.ToLowerInvariant(c));

        tokens.Add(sb.ToString());
    }

    private static bool HasAnyToken(List<string> tokens, HashSet<string> set)
    {
        foreach (string token in tokens)
        {
            if (set.Contains(token))
                return true;
        }

        return false;
    }

    private static void AccumulateTokens(List<string> tokens, int weightBonus, ref SignalAccumulator signals)
    {
        for (int i = 0; i < tokens.Count; i++)
        {
            string token = tokens[i];

            if (SettingsOverrideTokens.Contains(token))
                signals.HasSettingsOverride = true;

            if (UiDialogContextTokens.Contains(token))
                signals.HasUiDialogContext = true;

            if (ExplicitDialogueTokens.Contains(token))
            {
                signals.HasExplicitDialogue = true;
                signals.HasNonDialogDialogue = true;
                signals.DialogueScore += 4 + weightBonus;
                continue;
            }

            if (GeneralDialogueTokens.Contains(token))
            {
                // Ignore "sub" when acting as a UI prefix such as "subMenu" or "subHeading".
                if (token == "sub" && i + 1 < tokens.Count && SubCompoundUiFollowers.Contains(tokens[i + 1]))
                    continue;

                int score = 2 + weightBonus;
                signals.DialogueScore += score;
                if (token is "dialog" or "dialogs" or "dlg")
                {
                    signals.HasDialogToken = true;
                    signals.DialogTokenScore += score;
                }
                else
                {
                    signals.HasNonDialogDialogue = true;
                }
                continue;
            }

            if (ExplicitLoreTokens.Contains(token))
            {
                signals.HasExplicitLore = true;
                signals.LoreScore += 4 + weightBonus;
                continue;
            }

            if (ExplicitUiSettingsTokens.Contains(token))
            {
                signals.HasExplicitUiSettings = true;
                signals.UiScore += 4 + weightBonus;
                continue;
            }

            if (GeneralLoreTokens.Contains(token))
            {
                signals.LoreScore += 2 + weightBonus;
                continue;
            }

            if (GeneralUiTokens.Contains(token))
            {
                signals.UiScore += 2 + weightBonus;
            }
        }
    }

    private static ContentCategory ClassifyByTextShape(string cleanSource, bool isMultiLine, int wordCount)
    {
        if (cleanSource.Length == 0 || wordCount == 0)
            return ContentCategory.GeneralOther;

        if (HasSpeakerPrefix(cleanSource) || HasDialogueQuotes(cleanSource))
            return ContentCategory.DialogueAndSubtitles;

        if (LooksLikeUiPromptOrAlert(cleanSource, wordCount))
            return ContentCategory.UiAndSettings;

        if (LooksConversational(cleanSource, wordCount))
            return ContentCategory.DialogueAndSubtitles;

        int visibleChars = UiLengthGuard.CountVisibleGlyphChars(cleanSource);
        if (!isMultiLine
            && wordCount <= 3
            && visibleChars <= 28
            && !EndsWithSentencePunctuation(cleanSource)
            && ContainsLetter(cleanSource))
        {
            return ContentCategory.UiAndSettings;
        }

        return ContentCategory.GeneralOther;
    }

    private static bool LooksConversational(string cleanSource, int wordCount)
    {
        if (wordCount >= 6)
        {
            if (HasExpressiveDialoguePunctuation(cleanSource))
                return true;

            if (HasConversationalPronounOrCue(cleanSource))
                return true;
        }
        else if (wordCount >= 2)
        {
            if (HasExpressiveDialoguePunctuation(cleanSource))
                return true;

            if (EndsWithSentencePunctuation(cleanSource) && HasConversationalPronounOrCue(cleanSource))
                return true;
        }

        return false;
    }

    private static bool HasExpressiveDialoguePunctuation(string text) =>
        text.Contains('?', StringComparison.Ordinal)
        || text.Contains('؟', StringComparison.Ordinal)
        || text.Contains('!', StringComparison.Ordinal)
        || text.Contains("...", StringComparison.Ordinal)
        || text.Contains('…', StringComparison.Ordinal);

    private static bool LooksLikeUiPromptOrAlert(string cleanSource, int wordCount)
    {
        if (wordCount is < 2 or > 10)
            return false;

        foreach (string phrase in UiPromptPhrases)
        {
            if (cleanSource.Contains(phrase, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        if (wordCount <= 5 && cleanSource.Contains("not found", StringComparison.OrdinalIgnoreCase))
            return true;

        bool hasAreYouSure = cleanSource.Contains("are you sure", StringComparison.OrdinalIgnoreCase);
        if (hasAreYouSure && (wordCount <= 4
            || cleanSource.Contains("want to", StringComparison.OrdinalIgnoreCase)
            || cleanSource.Contains("wish to", StringComparison.OrdinalIgnoreCase)
            || cleanSource.Contains("like to", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (wordCount > 6 && !hasAreYouSure)
            return false;

        int wordIndex = 0;
        int actionVerbCount = 0;
        int firstActionVerbIdx = -1;
        bool hasConfirmVerb = false;
        int targetNounCount = 0;
        int firstTargetNounIdx = -1;
        int statusWordCount = 0;
        int firstStatusWordIdx = -1;

        int i = 0;
        while (i < cleanSource.Length)
        {
            while (i < cleanSource.Length && !char.IsLetter(cleanSource[i]))
                i++;

            int start = i;
            while (i < cleanSource.Length && (char.IsLetter(cleanSource[i]) || cleanSource[i] is '\'' or '’'))
                i++;

            if (i <= start)
                continue;

            string word = cleanSource[start..i].Trim('\'', '’').Replace('’', '\'');
            if (word.Length == 0)
                continue;

            if (UiPromptUnambiguousTokens.Contains(word))
                return true;

            if (UiPromptActionVerbs.Contains(word))
            {
                if (hasAreYouSure)
                    return true;

                if (actionVerbCount == 0)
                    firstActionVerbIdx = wordIndex;
                actionVerbCount++;
                if (string.Equals(word, "confirm", StringComparison.OrdinalIgnoreCase))
                    hasConfirmVerb = true;
            }

            if (UiPromptTargetNouns.Contains(word))
            {
                if (targetNounCount == 0)
                    firstTargetNounIdx = wordIndex;
                targetNounCount++;
            }

            if (UiPromptStatusWords.Contains(word))
            {
                if (statusWordCount == 0)
                    firstStatusWordIdx = wordIndex;
                statusWordCount++;
            }

            wordIndex++;
        }

        if (wordCount > 6)
            return false;

        if (hasConfirmVerb && actionVerbCount >= 2)
            return true;

        return HasDistinctPair(actionVerbCount, firstActionVerbIdx, targetNounCount, firstTargetNounIdx)
            || HasDistinctPair(actionVerbCount, firstActionVerbIdx, statusWordCount, firstStatusWordIdx)
            || HasDistinctPair(targetNounCount, firstTargetNounIdx, statusWordCount, firstStatusWordIdx);
    }

    private static bool HasDistinctPair(int countA, int firstIdxA, int countB, int firstIdxB)
    {
        if (countA == 0 || countB == 0)
            return false;

        return countA > 1 || countB > 1 || firstIdxA != firstIdxB;
    }

    private static bool HasSpeakerPrefix(string text)
    {
        int colonIdx = text.IndexOf(':', StringComparison.Ordinal);
        if (colonIdx is < 2 or > 28 || colonIdx + 2 >= text.Length)
            return false;

        ReadOnlySpan<char> prefix = text.AsSpan(0, colonIdx).Trim();
        ReadOnlySpan<char> rest = text.AsSpan(colonIdx + 1).Trim();
        if (prefix.IsEmpty || rest.IsEmpty || !char.IsLetter(prefix[0]))
            return false;

        int prefixWords = 0;
        bool inWord = false;
        foreach (char c in prefix)
        {
            if (c == ' ')
            {
                inWord = false;
                continue;
            }

            if (!char.IsLetter(c) && c is not ('.' or '-' or '\'' or '’'))
                return false;

            if (!inWord)
            {
                prefixWords++;
                inWord = true;
            }
        }

        if (prefixWords is 0 or > 3)
            return false;

        string prefixStr = prefix.ToString();
        if (NonSpeakerPrefixLabels.Contains(prefixStr))
            return false;

        if (prefixWords > 1)
        {
            foreach (string part in prefixStr.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (NonSpeakerPrefixLabels.Contains(part))
                    return false;
            }
        }

        string restStr = rest.ToString();
        if (!ContainsLetter(restStr))
            return false;

        int restWords = CountWords(restStr);
        return restWords >= 2 || EndsWithSentencePunctuation(restStr);
    }

    private static bool HasDialogueQuotes(string text)
    {
        if (text.Length < 4)
            return false;

        char first = text[0];
        char last = text[^1];
        if ((first == '"' && last == '"')
            || (first == '«' && last == '»')
            || (first == '“' && last == '”'))
        {
            return ContainsLetter(text);
        }

        int openGuillemet = text.IndexOf('«', StringComparison.Ordinal);
        if (openGuillemet >= 0)
        {
            int closeGuillemet = text.IndexOf('»', openGuillemet + 1);
            if (closeGuillemet > openGuillemet + 2)
                return true;
        }

        int firstQuote = text.IndexOf('"', StringComparison.Ordinal);
        if (firstQuote >= 0)
        {
            int secondQuote = text.IndexOf('"', firstQuote + 1);
            if (secondQuote > firstQuote + 2 && CountWords(text[(firstQuote + 1)..secondQuote]) >= 2)
                return true;
        }

        int openCurly = text.IndexOf('“', StringComparison.Ordinal);
        if (openCurly >= 0)
        {
            int closeCurly = text.IndexOf('”', openCurly + 1);
            if (closeCurly > openCurly + 2 && CountWords(text[(openCurly + 1)..closeCurly]) >= 2)
                return true;
        }

        return false;
    }

    private static bool HasConversationalPronounOrCue(string text)
    {
        int i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && !char.IsLetter(text[i]))
                i++;

            int start = i;
            while (i < text.Length && (char.IsLetter(text[i]) || text[i] is '\'' or '’'))
                i++;

            if (i > start)
            {
                string word = text[start..i].Trim('\'', '’').Replace('’', '\'');
                if (word.Length > 0 && ConversationalWords.Contains(word))
                    return true;
            }
        }

        return false;
    }

    private static int CountWords(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return 0;

        int count = 0;
        bool inWord = false;
        foreach (char c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                inWord = false;
            }
            else if (!inWord)
            {
                count++;
                inWord = true;
            }
        }

        return count;
    }

    private static bool EndsWithSentencePunctuation(string text)
    {
        if (text.Length == 0)
            return false;

        char last = text[^1];
        return last is '.' or '?' or '!' or '…' or '؟';
    }

    private static bool ContainsLetter(string text)
    {
        foreach (char c in text)
        {
            if (char.IsLetter(c))
                return true;
        }

        return false;
    }

    private struct SignalAccumulator
    {
        public int DialogueScore;
        public int UiScore;
        public int LoreScore;
        public int DialogTokenScore;
        public bool HasExplicitDialogue;
        public bool HasExplicitUiSettings;
        public bool HasExplicitLore;
        public bool HasSettingsOverride;
        public bool HasDialogToken;
        public bool HasNonDialogDialogue;
        public bool HasUiDialogContext;
    }
}
