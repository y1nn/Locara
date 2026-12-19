namespace Locara.Core;

public enum UnrealTextGroup { Other, Quoted, Speakers, Dialogue, Customized, EditorSelection, DetectedCalls, DetectedSpeakers, ReviewCalls, ReviewSpeakers, Animated, RichText, Interface }

public sealed record UnrealDisplayRow(
    string Id, string Source, string Target, string Context, string Path, string Locator, string Table,
    bool AutomaticSubtitle, bool Speaker, bool Quoted, UnrealDisplayMode Treatment, UnrealDetection? Detection = null);

/// <summary>One scan's active rows. Filters select concrete IDs, never future matches.</summary>
public sealed class UnrealDisplayCatalog
{
    public bool AutoDetectActive { get; private init; }
    private readonly string scope, package, version;
    private readonly IReadOnlyList<UnrealDisplayRow> rows;

    private UnrealDisplayCatalog(string scope, string package, string version, List<UnrealDisplayRow> rows)
    {
        this.scope = scope;
        this.package = package;
        this.version = version;
        this.rows = rows;
    }

    public static UnrealDisplayCatalog Read(ProjectStore project, CancellationToken token = default)
    {
        var settings = new ProjectSettings(project);
        string scope = settings.SourceScope, package = settings.ScannedPackage, version = settings.ScanVersion;
        if (settings.ScannedEngine != "unreal" || settings.ScannedSource != settings.Source)
            throw new InvalidOperationException("يلزم فحص مصدر Unreal الحالي لتعديل طريقة عرض النصوص.");

        var options = settings.ResolveUnrealDisplayOptions();
        var units = project.Units(limit: -1);
        var detections = UnrealTextDetector.Detect(units, token);
        var entries = new List<UnrealDisplayRow>(units.Count);
        foreach (var unit in units)
        {
            token.ThrowIfCancellationRequested();
            entries.Add(new(unit.Id, unit.Source, unit.Target, unit.Context, unit.Path, unit.Locator,
                UnrealArabicDisplayOptions.TableNamespace(unit),
                UnrealArabicDisplayOptions.IsAutomaticSubtitle(unit),
                UnrealArabicDisplayOptions.IsSpeaker(unit),
                IsQuoted(unit.Source) || IsQuoted(unit.Target), options.ModeFor(unit.Id), detections.GetValueOrDefault(unit.Id)));
        }

        var catalog = new UnrealDisplayCatalog(scope, package, version, entries) { AutoDetectActive = options.AutoDetectActive };
        catalog.EnsureCurrent(settings);
        return catalog;
    }

    private static bool IsQuoted(string value)
    {
        var span = value.AsSpan().Trim();
        return span.Length >= 2 && (span[0], span[^1]) is
            ('"', '"') or ('“', '”') or ('«', '»') or ('„', '“') or ('「', '」') or ('『', '』');
    }

    public IEnumerable<UnrealDisplayRow> Group(UnrealTextGroup group, IReadOnlySet<string>? selection = null) =>
        rows.Where(row => group switch
        {
            UnrealTextGroup.DetectedCalls => row.Detection is { Kind: UnrealDetectionKind.Call, Confidence: UnrealDetectionConfidence.High },
            UnrealTextGroup.DetectedSpeakers => row.Detection is { Kind: UnrealDetectionKind.Speaker, Confidence: UnrealDetectionConfidence.High },
            UnrealTextGroup.ReviewCalls => row.Treatment == UnrealDisplayMode.Inherit
                && row.Detection is { Kind: UnrealDetectionKind.Call, Confidence: UnrealDetectionConfidence.Review },
            UnrealTextGroup.ReviewSpeakers => row.Treatment == UnrealDisplayMode.Inherit
                && row.Detection is { Kind: UnrealDetectionKind.Speaker, Confidence: UnrealDetectionConfidence.Review },
            UnrealTextGroup.Animated => IsAnimated(row),
            UnrealTextGroup.RichText => row.Source.Contains("</>", StringComparison.Ordinal)
                || row.Source.Contains("<text ", StringComparison.OrdinalIgnoreCase),
            UnrealTextGroup.Interface => !row.AutomaticSubtitle && !row.Speaker && !IsAnimated(row)
                && UiKey.IsMatch(row.Table + " " + row.Context + " " + row.Locator),
            UnrealTextGroup.Other => !row.AutomaticSubtitle,
            UnrealTextGroup.Quoted => row.Quoted && !row.AutomaticSubtitle,
            UnrealTextGroup.Speakers => row.Speaker,
            UnrealTextGroup.Dialogue => row.AutomaticSubtitle && !row.Speaker,
            UnrealTextGroup.Customized => row.Treatment != UnrealDisplayMode.Inherit,
            UnrealTextGroup.EditorSelection => selection?.Contains(row.Id) == true,
            _ => false
        });

    private static readonly System.Text.RegularExpressions.Regex UiKey =
        new(@"(?:^|[^a-z])(?:ui|hud|menus?|settings?|buttons?|options?)(?![a-z])",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    internal static bool IsAnimated(UnrealDisplayRow row) =>
        row.Context.Contains("Typewriter", StringComparison.OrdinalIgnoreCase)
        || row.Context.Contains("AnimatedText", StringComparison.OrdinalIgnoreCase)
        || row.Locator.Contains("Typewriter", StringComparison.OrdinalIgnoreCase)
        || row.Locator.Contains("AnimatedText", StringComparison.OrdinalIgnoreCase)
        || UnrealCompatibility.Markers.Any(marker => row.Table.Contains(marker, StringComparison.OrdinalIgnoreCase)
            || row.Context.Contains(marker, StringComparison.OrdinalIgnoreCase)
            || row.Locator.Contains(marker, StringComparison.OrdinalIgnoreCase));

    public static bool Matches(UnrealDisplayRow row, string? table, string search, bool exact)
    {
        if (table != null && !string.Equals(table, row.Table, StringComparison.Ordinal)) return false;
        if (search.Length == 0) return true;
        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        if (exact)
            return string.Equals(row.Source.Trim(), search, comparison) || string.Equals(row.Target.Trim(), search, comparison);
        return row.Source.Contains(search, comparison) || row.Target.Contains(search, comparison)
            || row.Context.Contains(search, comparison) || row.Path.Contains(search, comparison)
            || row.Table.Contains(search, comparison) || row.Locator.Contains(search, comparison);
    }

    public void Apply(ProjectStore project, IEnumerable<string> selected, UnrealDisplayMode treatment)
    {
        var settings = new ProjectSettings(project);
        EnsureCurrent(settings);
        var ids = selected.ToHashSet(StringComparer.Ordinal);
        if (ids.Count == 0 || !ids.IsSubsetOf(rows.Select(r => r.Id)))
            throw new InvalidOperationException("تغيّرت النصوص النشطة. حدّث المجموعة وحاول مجددًا.");
        settings.SetUnrealDisplayModes(ids, treatment, version);
    }

    private void EnsureCurrent(ProjectSettings settings)
    {
        if (scope != settings.SourceScope || package != settings.ScannedPackage || version != settings.ScanVersion
            || settings.ScannedEngine != "unreal" || settings.ScannedSource != settings.Source)
            throw new InvalidOperationException("تغيّرت النصوص النشطة. حدّث المجموعة وحاول مجددًا.");
    }
}
