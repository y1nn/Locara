using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Locara.Core;
using static Locara.Desktop.StudioStrings;

namespace Locara.Desktop;

internal sealed class CompatibilityWindow : Window
{
    private readonly CheckBox remember = new();
    internal bool Remember => remember.IsChecked == true;
    internal DisplayGroups Selection { get; }

    internal static string Warning(UnrealReport? report)
    {
        if (report == null) return "";
        var lines = new List<string>();
        if (report.Changed) lines.Add(L("تغيّر ملف تشغيل أو اختفى. تحقّق من إصدار اللعبة قبل إعادة التثبيت.",
            "An executable changed or disappeared. Check the game version before reinstalling."));
        if (report.Signals.Length > 0) lines.Add(L(
            "توجد مؤشرات على نص متحرّك. قد تظهر بعض الكلمات مفكّكة حتى مع سلامة الترجمة والخط. جرّب حزمة الاختبار.",
            "The game may use animated text. Letters may appear disconnected even with valid fonts and translations. Try a diagnostic build."));
        if (report.Alternatives.Length > 0) lines.Add(L("توجد نسخة محتملة أخرى. قارن مسار اللعبة بمسار التشغيل.",
            "Possible second copy. Compare the selected path with the launch location."));
        if (report.Incomplete) lines.Add(L("تعذّر فحص بعض الملفات أو المجلدات.", "Some files or folders could not be checked."));
        return string.Join("\n", lines);
    }

    private static string NameOf(DisplayGroup group) => group switch
    {
        DisplayGroup.Interface => L("القوائم والواجهة", "Menus and UI"),
        DisplayGroup.Dialogue => L("الحوار", "Dialogue"),
        DisplayGroup.Subtitles => L("الترجمة السفلية", "Subtitles"),
        DisplayGroup.Animated => L("النص المتحرّك", "Animated text"),
        DisplayGroup.RichText => L("النص المنسّق", "Rich text"),
        DisplayGroup.Symbols => L("الرموز والأرقام", "Icons and digits"),
        _ => L("نصوص أخرى", "Other")
    };

    internal CompatibilityWindow(UnrealReport? report, ArabicFontChoice font, ArabicFontMetrics? metrics, DisplayGroups groups,
        DiagnosticSlot[] slots, string engine, FontFamily? previewFont)
    {
        Title = L("التوافق والتشخيص", "Compatibility and diagnostics");
        Width = 830;
        Height = 735;
        MinHeight = 440;
        MinWidth = 620;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FlowDirection = English ? FlowDirection.LeftToRight : FlowDirection.RightToLeft;
        ThemeManager.AttachWindow(this);
        Selection = groups;
        var layout = DialogLayout.Create(Title, L("الفحص للقراءة فقط. تسري تغييرات المجموعات عند البناء التالي لهذا المصدر.",
            "Checks are read-only. Group changes take effect on the next build for this source."));
        var actions = DialogLayout.AddFooter(layout);
        var save = new Button { Content = L("حفظ الإعدادات", "Save settings"), IsDefault = true };
        save.SetResourceReference(StyleProperty, "PrimaryButtonStyle");
        save.Click += (_, _) => DialogResult = true;
        actions.Children.Add(save);
        actions.Children.Add(DialogLayout.CancelButton());

        static TextBlock Line(string text, bool heading = false)
        {
            var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = heading ? 15 : 13,
                FontWeight = heading ? FontWeights.SemiBold : FontWeights.Normal, Margin = new Thickness(0, heading ? 12 : 3, 0, 5) };
            block.SetResourceReference(ForegroundProperty, heading ? "TextPrimary" : "TextSecondary");
            return block;
        }
        var body = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        string warning = Warning(report);
        if (warning.Length > 0)
        {
            var alert = Line(warning);
            alert.SetResourceReference(ForegroundProperty, "WarningFg");
            body.Children.Add(alert);
        }
        var paths = new StackPanel();
        if (report != null)
        {
            var details = new List<string> { report.Root };
            foreach (var file in report.Files) details.Add($"{file.RelativePath}\nSHA-256  {file.Sha256}");
            details.AddRange(report.Alternatives.Select(alt => L("نسخة محتملة  ", "Possible copy  ") + alt));
            paths.Children.Add(new TextBox { Text = string.Join("\n\n", details), IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
                FlowDirection = FlowDirection.LeftToRight, Margin = new Thickness(0, 6, 0, 4) });
            if (report.Changed && report.Files.Length > 0 && !report.Incomplete)
            {
                remember.Content = L("اعتماد البصمة الحالية للمقارنة بعد مراجعة التحديث", "Use the current fingerprint as baseline after reviewing the update");
                paths.Children.Add(remember);
            }
            if (report.Files.Length > 0 && report.Signals.Length == 0)
                body.Children.Add(Line(L("لم نرصد مؤشرات معروفة للنص المتحرّك. الفحص محدود، فتحقّق من اتصال الحروف داخل اللعبة.",
                    "No known animated text indicators found. This scan is limited. Check letter joining in the game.")));
            if (report.Signals.Length > 0) body.Children.Add(Line(string.Join("  ·  ", report.Signals)));
        }
        if (report is { Files.Length: > 0 } || report?.Changed == true)
            body.Children.Add(new Expander { Header = L("مسارات اللعبة وبصمات التشغيل", "Game paths and executable fingerprints"), Content = paths,
                IsExpanded = report.Changed || report.Alternatives.Length > 0 });
        else body.Children.Add(Line(L("لا يوجد ملف تشغيل متاح للفحص في هذا المصدر.", "No executable available in this source.")));

        body.Children.Add(Line(L("الخط المحدد", "Selected font") + "  ·  " + font.DisplayName, true));
        if (metrics != null)
        {
            string mark = metrics.Tatweel ? L("متاح", "present") : L("غير متاح", "absent");
            body.Children.Add(Line(L($"تغطية FE70–FEFF ‏{metrics.PresentationForms}/144   ·   التطويل U+0640 ‏{mark}",
                $"FE70–FEFF coverage {metrics.PresentationForms}/144   ·   Tatweel U+0640 {mark}")));
            if (metrics.InheritedAdvances is > 0)
                body.Children.Add(Line(L($"ترث {metrics.InheritedAdvances} محارف مقاييسها من مكوّن آخر (USE_MY_METRICS). قد لا يؤثر تغيير العرض الخارجي عليها.",
                    $"{metrics.InheritedAdvances} characters inherit metrics from a component (USE_MY_METRICS). Changing the outer advance may have no effect.")));
        }
        else body.Children.Add(Line(L("تعذّرت قراءة مقاييس هذا الخط.", "Could not read metrics for this font.")));

        body.Children.Add(Line(L("مقارنة اتجاه النص", "Compare text direction"), true));
        const string logical = ProjectService.DiagnosticText;
        string shaped = ArabicTextEngine.Shape(logical);
        string wrongOrder = string.Join(" ", logical.Split(' ').Select(word =>
            ArabicTextEngine.HasArabic(word) ? new string(ArabicTextEngine.Shape(word).Reverse().ToArray()) : word));
        var examples = new[] {
            (L("عربي طبيعي", "Logical RTL"), logical),
            (L("رسم من اليسار لليمين", "Drawn left to right"), wrongOrder),
            (L("قلب مزدوج", "Reversed twice"), new string(shaped.Reverse().ToArray()))
        };
        foreach (var (label, sample) in examples)
        {
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var key = Line(label);
            key.Width = 175;
            row.Children.Add(key);
            // Isolate each glyph in the two broken examples so WPF cannot silently fix
            // the very bidi error we are illustrating. The control sample uses normal shaping.
            var line = new StackPanel { Orientation = Orientation.Horizontal, FlowDirection = FlowDirection.LeftToRight,
                HorizontalAlignment = HorizontalAlignment.Center };
            foreach (var piece in sample == logical ? new[] { sample } : sample.Select(c => c.ToString()))
            {
                var value = new TextBlock { Text = piece, FontSize = 21, FlowDirection = FlowDirection.RightToLeft };
                if (previewFont != null) value.FontFamily = previewFont;
                line.Children.Add(value);
            }
            row.Children.Add(line);
            body.Children.Add(row);
        }
        body.Children.Add(Line(L("أمثلة تقريبية. قارن اتجاه الكلمات والأرقام بما يظهر في اللعبة. اترك التفاف السطور للمحرّك.",
            "Illustrations only. Compare word and number order in game. Leave line wrapping to the engine.")));

        var rules = new StackPanel();
        rules.Children.Add(Line(L("تظل إعدادات المحرك الحالية فعّالة عند اختيار «تلقائي». تخصيص سطر Unreal له الأولوية على المجموعة.",
            "Automatic keeps current engine behavior. Individual Unreal overrides take priority.")));
        bool acceptsFonts = engine is "unreal" or "unity";
        var fontOptions = new List<(string Key, string Label)> { ("", L("خط المشروع", "Project font")), (DisplayGroups.Preserve, L("إبقاء الملف الأصلي", "Keep original file")) };
        fontOptions.AddRange(ArabicFontCatalog.BuiltInFonts.Where(f => ArabicFontCatalog.ResolveBilingual(f).Choice.Id == f.Id)
            .Select(f => (f.Id, f.DisplayName.Split('—')[0].Trim())));
        ComboBox PickFont<TKey>(Dictionary<TKey, string> values, TKey key) where TKey : notnull
        {
            var pick = new ComboBox { ItemsSource = fontOptions.Select(o => o.Key == "" && key is string
                    ? L("حسب المجموعة", "Use group setting") : o.Label).ToArray(),
                SelectedIndex = Math.Max(0, fontOptions.FindIndex(o => o.Key == values.GetValueOrDefault(key))), Margin = new Thickness(3) };
            pick.SelectionChanged += (_, _) =>
            {
                if (pick.SelectedIndex > 0) values[key] = fontOptions[pick.SelectedIndex].Key;
                else values.Remove(key);
            };
            return pick;
        }

        Grid Row(FrameworkElement label, FrameworkElement? mode, FrameworkElement? face)
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(mode == null ? 0 : 1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(acceptsFonts ? 1.3 : 0, GridUnitType.Star) });
            row.Children.Add(label);
            if (mode != null) { Grid.SetColumn(mode, 1); row.Children.Add(mode); }
            if (face != null) { Grid.SetColumn(face, 2); row.Children.Add(face); }
            return row;
        }
        rules.Children.Add(Row(Line(L("المجموعة", "Group"), true), Line(L("المعالجة", "Treatment"), true),
            acceptsFonts ? Line(L("مورد الخط", "Font resource"), true) : null));
        foreach (var group in Enum.GetValues<DisplayGroup>())
        {
            if (group == DisplayGroup.Symbols && !acceptsFonts) continue;
            var mode = new ComboBox { Margin = new Thickness(3), ItemsSource = new[] {
                L("تلقائي", "Automatic"), L("ترتيب منطقي", "Logical"), L("تشكيل مسبق", "Pre-shape"), L("محاذاة لليسار", "Anchor left") },
                SelectedIndex = (int)groups.Text.GetValueOrDefault(group) };
            mode.SelectionChanged += (_, _) =>
            {
                if (mode.SelectedIndex > 0) groups.Text[group] = (UnrealDisplayMode)mode.SelectedIndex;
                else groups.Text.Remove(group);
            };
            if (group == DisplayGroup.Symbols) mode.Visibility = Visibility.Hidden;
            rules.Children.Add(Row(Line(NameOf(group)), mode,
                acceptsFonts && group is not (DisplayGroup.Animated or DisplayGroup.RichText) ? PickFont(groups.Fonts, group) : null));
        }
        rules.Children.Add(Line(acceptsFonts
            ? L("تُصنّف ملفات الخطوط المستقلة حسب أسمائها. قد يشترك أكثر من عنصر في خط واحد. تخصيص مورد محدد يتقدّم على المجموعة.",
                "Standalone font files are grouped by name. Multiple elements can share a font. Specific resource overrides take priority.")
            : L("هذا المحرك لا يتيح استبدال ملفات خطوط منفصلة هنا.", "This engine does not expose separate font replacements here.")));
        body.Children.Add(new Expander { Header = L("تخصيص المجموعات", "Customize groups"), Content = rules, Margin = new Thickness(0, 10, 0, 6) });
        if (acceptsFonts && (slots.Length > 0 || groups.Slots.Count > 0))
        {
            var list = new StackPanel();
            list.Children.Add(Line(L("طابق الرقم بين F و Z في نسخة الاختبار مع اسم الملف هنا.", "Match the number between F and Z in the diagnostic build to a resource here.")));
            foreach (string resource in slots.Select(s => s.Resource).Concat(groups.Slots.Keys).Distinct())
            {
                int? number = slots.FirstOrDefault(s => s.Resource == resource)?.Number;
                var label = Line($"{number:D3}  {resource}");
                label.FlowDirection = FlowDirection.LeftToRight;
                list.Children.Add(Row(label, null, PickFont(groups.Slots, resource)));
            }
            body.Children.Add(new Expander { Header = L("خطوط آخر حزمة اختبار", "Last diagnostic font slots"), Content = list });
        }
        layout.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = layout;
    }
}
