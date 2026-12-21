using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Locara.Core;

namespace Locara.Desktop;

internal sealed partial class ArabicInspectionWindow
{
    private void RenderPreview()
    {
        if (!ready) return;
        var unit = SelectedUnit;
        suggested = null;
        if (unit == null)
        {
            details.Text = diagnostics.Text = "";
            SetText(original, "");
            SetText(translation, "");
            SetText(preview, "");
            SetText(proposal, "");
            UpdateActions();
            return;
        }

        int chars = width.SelectedItem is int selectedWidth ? selectedWidth : ArabicInspection.HistoryWidth;
        var format = mode.SelectedIndex == 1 ? ArabicPreviewMode.PreShaped : ArabicPreviewMode.Logical;
        var report = ArabicInspection.Inspect(unit, chars, format, session.Engine);
        SetText(original, unit.Source);
        SetText(translation, unit.Target);
        SetText(preview, report.Preview.DisplayText);
        var font = (fonts.SelectedItem as FontOption)?.Family;
        if (font == null) preview.ClearValue(FontFamilyProperty);
        else preview.FontFamily = font;
        bool shaped = format == ArabicPreviewMode.PreShaped;
        preview.FlowDirection = !shaped && report.Preview.HasArabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        preview.TextAlignment = shaped && report.Preview.HasArabic ? TextAlignment.Right : TextAlignment.Left;

        suggested = ArabicInspection.ProposeRepair(unit, session.Engine);
        SetText(proposal, suggested?.Target ?? "");
        string state = unit.Status switch
        {
            "approved" => L("معتمد · محمي", "Approved · protected"),
            "pending" => L("بانتظار الترجمة", "Pending translation"),
            "imported" => L("مسودة مستوردة", "Imported draft"),
            "translated" => L("مسودة", "Draft"),
            "conflict" => L("تعارض", "Conflict"),
            "skipped" => L("متخطّى", "Skipped"),
            _ => ""
        };
        details.Text = state;
        var lines = FindingLabels(report.Findings).ToList();
        if (!report.Findings.HasFlag(ArabicInspectionFinding.LargeText))
        {
            var result = report.Preview;
            lines.Insert(0, L(
                $"الأسطر الأصلية في الترجمة {report.Original.LineCount} · بعد الالتفاف {result.LineCount} · الأطول {result.MaxVisibleLineLength}/{result.BoxWidthChars}",
                $"Saved lines {report.Original.LineCount} · wrapped lines {result.LineCount} · longest {result.MaxVisibleLineLength}/{result.BoxWidthChars}"));
        }
        if (report.SampleCodePoints.Count > 0) lines.Add(FontCoverage(report.SampleCodePoints));
        if (suggested != null) lines.Add(L("الإصلاح المقترح", "Proposed repair") + " · " + RepairLabel(suggested.Kind));
        else if (unit.Status is "translated" or "imported")
            lines.Add(L("لا يتوفر إصلاح تلقائي لهذا السطر.", "No automatic repair available for this line."));
        diagnostics.Text = string.Join("\n", lines);
        UpdateActions();
    }

    private string FontCoverage(IReadOnlyList<int> codePoints)
    {
        var face = new Typeface(preview.FontFamily, preview.FontStyle, preview.FontWeight, preview.FontStretch);
        if (!face.TryGetGlyphTypeface(out GlyphTypeface glyphs))
            return L("تغطية الخط غير متاحة لهذا الخط المركّب.", "Direct coverage is unavailable for this composite font.");

        int[] missing = codePoints.Where(code => !glyphs.CharacterToGlyphMap.TryGetValue(code, out ushort glyph) || glyph == 0).ToArray();
        if (missing.Length == 0)
            return L($"الخط المحدد يغطي {codePoints.Count} محرفًا مختلفًا.", $"The selected face covers {codePoints.Count} distinct characters.");

        string sample = string.Join(", ", missing.Take(5).Select(code => $"U+{code:X4}"));
        return L($"محارف بلا رسم في الخط المحدد: {missing.Length} ({sample})",
            $"Missing glyphs in the selected face: {missing.Length} ({sample})");
    }

    private static IEnumerable<string> FindingLabels(ArabicInspectionFinding findings)
    {
        if (findings.HasFlag(ArabicInspectionFinding.Empty)) yield return L("الترجمة فارغة.", "The translation is empty.");
        if (findings.HasFlag(ArabicInspectionFinding.LargeText))
            yield return L("يتجاوز هذا النص الحدّ المخصص للمعاينة.", "This text exceeds the preview limit.");
        if (findings.HasFlag(ArabicInspectionFinding.NoArabic))
            yield return L("لا تظهر أحرف عربية في الترجمة.", "No Arabic characters were found in the translation.");
        if (findings.HasFlag(ArabicInspectionFinding.MixedScript))
            yield return L("يختلط النص العربي باللاتيني. افحص الترتيب.", "Arabic and Latin scripts are mixed. Check their order.");
        if (findings.HasFlag(ArabicInspectionFinding.DirectionControls))
            yield return L("تحتوي الترجمة على علامات تحكّم بالاتجاه.", "The translation contains direction controls.");
        if (findings.HasFlag(ArabicInspectionFinding.PresentationForms))
            yield return L("تحتوي الترجمة المحفوظة على أشكال عربية جاهزة.", "The saved translation already contains Arabic presentation forms.");
        if (findings.HasFlag(ArabicInspectionFinding.ProtectedTokens))
            yield return L("تغيّرت رموز محمية أو وسوم التنسيق.", "Protected placeholders or markup changed.");
        if (findings.HasFlag(ArabicInspectionFinding.WrappedOverflow))
            yield return L("يتجاوز سطر عرض الصندوق حتى بعد الالتفاف.", "A line exceeds the box width after wrapping.");
        else if (findings.HasFlag(ArabicInspectionFinding.UnwrappedOverflow))
            yield return L("يتجاوز سطر العرض قبل الالتفاف.", "A line exceeds the width before wrapping.");
        if (findings.HasFlag(ArabicInspectionFinding.UiLength))
            yield return L("قد تكون الترجمة طويلة لعنصر الواجهة.", "The translation may be long for this UI element.");
    }

    private static string RepairLabel(ArabicRepairKind kind)
    {
        var labels = new List<string>(2);
        if (kind.HasFlag(ArabicRepairKind.QuestionMark)) labels.Add(L("علامة الاستفهام العربية", "Arabic question mark"));
        if (kind.HasFlag(ArabicRepairKind.RepeatedSpaces)) labels.Add(L("المسافات المتكررة", "Repeated spaces"));
        return string.Join(" · ", labels);
    }

    private static string Metrics(ArabicInspectionMetrics metrics) =>
        L($"{metrics.LineCount} أسطر · أطول سطر {metrics.LongestLine} · {metrics.RawCharacters} محرفًا شاملًا المسافات",
            $"{metrics.LineCount} lines · longest {metrics.LongestLine} · {metrics.RawCharacters} characters including spaces");

    private static TextBlock MessageText(string text = "") => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 6)
    };

    private static TextBox ReadBox() => new()
    {
        IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MinHeight = 58, MaxHeight = 105
    };

    private static void SetText(TextBox box, string text)
    {
        box.Text = text;
        box.FlowDirection = ArabicTextEngine.HasArabic(text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
    }

    private static string Compact(string text) => text.Length <= 160 ? text : text[..80] + "…" + text[^78..];

    private static void Identify(DependencyObject target, string id, string name)
    {
        AutomationProperties.SetAutomationId(target, id);
        AutomationProperties.SetName(target, name);
    }

    private static void SetupButton(Button button, string id, string label, Func<Task> click)
    {
        button.Content = label;
        Identify(button, id, label);
        button.Click += async (_, _) => await click();
    }

    private static TabItem Tab(string id, string label, UIElement content)
    {
        var tab = new TabItem { Header = label, Content = content };
        Identify(tab, id, label);
        return tab;
    }

    private static FrameworkElement InlineLabel(Control control, string id, string label)
    {
        Identify(control, id, label);
        var pair = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 0, 10, 4) };
        pair.Children.Add(new Label { Content = label, Target = control, VerticalAlignment = VerticalAlignment.Center });
        pair.Children.Add(control);
        return pair;
    }

    private static FrameworkElement Labeled(Control control, string id, string label)
    {
        Identify(control, id, label);
        var stack = new StackPanel { Margin = new(0, 0, 0, 8) };
        stack.Children.Add(new Label { Content = label, Target = control });
        stack.Children.Add(control);
        return stack;
    }

    private static Grid Split(UIElement first, UIElement second) =>
        Columns(first, second, new GridLength(1, GridUnitType.Star), new GridLength(2.6, GridUnitType.Star),
            new Thickness(10));

    private static Grid Columns(UIElement first, UIElement second, GridLength? left = null,
        GridLength? right = null, Thickness margin = default)
    {
        var grid = new Grid { Margin = margin };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = left ?? new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = right ?? new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(first);
        Grid.SetColumn(second, 2);
        grid.Children.Add(second);
        return grid;
    }

    private static ScrollViewer Scroll(UIElement content) => new()
    {
        Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };

    private static string L(string ar, string en) => StudioStrings.L(ar, en);
}
