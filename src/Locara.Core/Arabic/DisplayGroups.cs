using System.Text.Json;
using System.Text.RegularExpressions;

namespace Locara.Core;

public enum DisplayGroup { General, Dialogue, Subtitles, Interface, Symbols, Animated, RichText }

/// <summary>Overrides apply to a source, never to the user's other projects.</summary>
public sealed record DisplayGroups
{
    public Dictionary<DisplayGroup, string> Fonts { get; init; } = [];
    public Dictionary<DisplayGroup, UnrealDisplayMode> Text { get; init; } = [];
    public Dictionary<string, string> Slots { get; init; } = [];
    public const string Preserve = "original";
    private static string Key(ProjectStore store) => "display-groups-v1:" + new ProjectSettings(store).SourceScope;
    public static DisplayGroups Read(ProjectStore store)
    {
        try
        {
            string value = store.Get(Key(store));
            if (value.Length > 0 && JsonSerializer.Deserialize<DisplayGroups>(value) is { } groups && groups.Valid()) return groups;
        }
        catch (JsonException) { }
        return new();
    }

    private bool Valid() => Fonts != null && Text != null && Slots != null && Slots.Count <= 999
        && Fonts.Keys.Concat(Text.Keys).All(k => Enum.IsDefined(k))
        && Text.Values.All(m => Enum.IsDefined(m))
        && Fonts.Values.Concat(Slots.Values).All(value => value == Preserve || ArabicFontCatalog.BuiltInFonts.Any(f => f.Id == value));

    public void Save(ProjectStore store)
    {
        if (!Valid()) throw new InvalidDataException("Invalid display group.");
        store.Set(Key(store), JsonSerializer.Serialize(this));
    }

    internal string? Digest => Fonts.Count + Slots.Count + Text.Count == 0 ? null
        : Identity.Hash(JsonSerializer.SerializeToUtf8Bytes(new
        {
            fonts = Fonts.OrderBy(kv => (int)kv.Key).Select(kv => new { key = kv.Key, value = kv.Value }),
            text = Text.OrderBy(kv => (int)kv.Key).Select(kv => new { key = kv.Key, value = kv.Value }),
            slots = Slots.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => new { key = kv.Key, value = kv.Value })
        }));

    public static DisplayGroup ClassifyFont(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        bool Contains(params string[] parts) => parts.Any(p => name.Contains(p, StringComparison.OrdinalIgnoreCase));
        if (Contains("icon", "symbol", "digit", "number", "glyph", "emoji", "dingbat", "awesome")) return DisplayGroup.Symbols;
        if (Contains("subtitle", "caption")) return DisplayGroup.Subtitles;
        if (Contains("dialog", "speech", "conversation", "narrat")) return DisplayGroup.Dialogue;
        if (Contains("menu", "hud", "button", "mono", "condensed", "narrow", "interface", "label")
            || name.StartsWith("UI", StringComparison.OrdinalIgnoreCase)
            || name.Contains("UI-", StringComparison.Ordinal) || name.EndsWith("UI", StringComparison.Ordinal)
            || Regex.IsMatch(path, @"(?:^|[/\\])UI(?:[/\\]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return DisplayGroup.Interface;
        return DisplayGroup.General;
    }

    public static DisplayGroup ClassifyText(Unit unit, string engine)
    {
        string cue = unit.Context + " " + unit.Locator;
        if (UnrealCompatibility.Markers.Any(m => cue.Contains(m, StringComparison.OrdinalIgnoreCase))
            || cue.Contains("typewriter", StringComparison.OrdinalIgnoreCase) || cue.Contains("animatedtext", StringComparison.OrdinalIgnoreCase))
            return DisplayGroup.Animated;
        if (unit.Source.Contains("</>", StringComparison.Ordinal)
            || Regex.IsMatch(unit.Source, @"</[a-zA-Z][^<>]*>")) return DisplayGroup.RichText;
        if (cue.Contains("subtitle", StringComparison.OrdinalIgnoreCase) || cue.Contains("caption", StringComparison.OrdinalIgnoreCase))
            return DisplayGroup.Subtitles;
        if (engine == "unreal" && UnrealArabicDisplayOptions.IsAutomaticSubtitle(unit)) return DisplayGroup.Dialogue;
        return ContentCategoryClassifier.ClassifyUnit(unit, engine) switch
        {
            ContentCategory.DialogueAndSubtitles => DisplayGroup.Dialogue,
            ContentCategory.UiAndSettings => DisplayGroup.Interface,
            _ => DisplayGroup.General
        };
    }

    internal ArabicFontChoice? Resolve(string path, ArabicFontChoice fallback)
    {
        string? value = Slots.GetValueOrDefault(path) ?? Fonts.GetValueOrDefault(ClassifyFont(path));
        if (value == Preserve) return null;
        return ArabicFontCatalog.BuiltInFonts.FirstOrDefault(f => f.Id == value) ?? fallback;
    }
}

public sealed record DiagnosticSlot(int Number, string Resource, DisplayGroup Group);
internal sealed class DiagnosticSlots
{
    private readonly Dictionary<string, DiagnosticSlot> slots = new(StringComparer.OrdinalIgnoreCase);
    internal IReadOnlyCollection<DiagnosticSlot> Items => slots.Values;
    private readonly Lazy<byte[]> face = new(() => ArabicFontCatalog.LoadBytes(
        ArabicFontCatalog.BuiltInFonts.Single(f => f.Id == DiagnosticFont.FontId)));

    internal byte[] Mark(string path)
    {
        if (!slots.TryGetValue(path, out var item))
        {
            if (slots.Count >= 999) throw new NotSupportedException("Too many diagnostic fonts.");
            slots.Add(path, item = new(slots.Count + 1, path, DisplayGroups.ClassifyFont(path)));
        }
        return DiagnosticFont.Mark(face.Value, item.Number);
    }
}
