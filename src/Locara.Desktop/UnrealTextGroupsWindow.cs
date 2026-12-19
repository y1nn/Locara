using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using Locara.Core;
using static Locara.Desktop.StudioStrings;

namespace Locara.Desktop;

public partial class MainWindow
{
    private async void OpenUnrealTextGroups(object sender, RoutedEventArgs e)
    {
        if (projectPath is not { } path || openingProject || work != null || editorRunLocked) return;
        bool fromEditor = sender == EditorUnrealGroups;
        if (fromEditor && !Rows.IsEnabled) return;
        var ids = fromEditor
            ? Rows.SelectedItems.OfType<Unit>().Select(row => row.Id).ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);

        await Run(async token =>
        {
            var catalog = await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                return UnrealDisplayCatalog.Read(project, token);
            }, token);
            token.ThrowIfCancellationRequested();
            if (!IsLoaded || projectPath != path || openingProject) return;
            var dialog = new UnrealTextGroupsWindow(catalog, ids) { Owner = this };
            if (dialog.ShowDialog() != true || projectPath != path) return;
            token.ThrowIfCancellationRequested();
            var selected = dialog.SelectedIds;
            var mode = dialog.Treatment;
            await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                catalog.Apply(project, selected, mode);
            }, token);
            Notify(L($"حُفظ إعداد العرض لـ {selected.Length:N0} نص. أعد البناء أو حدّث التثبيت لتطبيقه.",
                $"Display settings saved for {selected.Length:N0} lines. Rebuild or update the installation to apply them."), NoticeKind.Success);
        });
    }
}

internal sealed class UnrealTextGroupsWindow : Window
{
    private sealed record GroupOption(UnrealTextGroup Group, string Label);
    private sealed record TableOption(string? Namespace, string Label);
    private sealed record ModeOption(UnrealDisplayMode Mode, string Label);
    private sealed record Entry(UnrealDisplayRow Row, string ModeLabel)
    {
        public string Reason => Row.Detection?.Reason switch
        {
            "matched-dialogue" => L("النص الأصلي يطابق حوارًا معروفًا.", "The source matches known dialogue."),
            "quoted-prose" => L("نص مقتبس بلا حوار مطابق.", "Quoted text without matching dialogue."),
            "call-metadata" => L("يشير الجدول أو المفتاح إلى مكالمة.", "The namespace or key suggests a call."),
            "confirmed-speaker" => L("اسم متحدث معروف تؤكده قرائن إضافية.", "A known speaker name with supporting evidence."),
            "repeated-vocative" => L("اسم متكرر ورد في نداءات مختلفة.", "A repeated name addressed in separate lines."),
            "known-name" => L("يطابق اسم متحدث دون قرائن إضافية.", "A speaker name without supporting context."),
            "vocative" => L("ورد الاسم في نداء داخل حوار.", "The name appears in direct address."),
            "speaker-metadata" => L("يشير الجدول أو المفتاح إلى متحدث.", "The namespace or key suggests a speaker."),
            _ => ModeLabel
        };
        public string Resource => $"{Row.Path}\n{Row.Locator}";
    }

    private readonly UnrealDisplayCatalog catalog;
    private readonly IReadOnlySet<string> editorIds;
    private readonly ComboBox group = new() { DisplayMemberPath = nameof(GroupOption.Label) };
    private readonly ComboBox table = new() { DisplayMemberPath = nameof(TableOption.Label) };
    private readonly TextBox search = new();
    private readonly CheckBox exact = new() { Content = L("تطابق تام", "Exact match"), VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox all = new() { Content = L("كل نتائج البحث", "All matching rows") };
    private readonly ComboBox treatment = new() { DisplayMemberPath = nameof(ModeOption.Label), MinWidth = 205 };
    private readonly TextBlock counts = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Button apply = new() { Content = L("حفظ التخصيص", "Save changes"), IsEnabled = false };
    private readonly DataGrid grid = new()
    {
        IsReadOnly = true, AutoGenerateColumns = false, CanUserAddRows = false,
        SelectionMode = DataGridSelectionMode.Extended, SelectionUnit = DataGridSelectionUnit.FullRow,
        EnableRowVirtualization = true, RowHeight = 38, HeadersVisibility = DataGridHeadersVisibility.Column
    };
    private UnrealDisplayRow[] groupRows = [];
    private Entry[] visible = [];
    internal string[] SelectedIds { get; private set; } = [];
    internal UnrealDisplayMode Treatment { get; private set; }

    internal UnrealTextGroupsWindow(UnrealDisplayCatalog catalog, IReadOnlySet<string> editorIds)
    {
        this.catalog = catalog;
        this.editorIds = editorIds;
        Title = L("تخصيص عرض مجموعات النصوص", "Customize text groups");
        Width = Math.Min(1040, SystemParameters.WorkArea.Width);
        Height = Math.Min(710, SystemParameters.WorkArea.Height);
        MinWidth = 730;
        MinHeight = 495;
        FlowDirection = English ? FlowDirection.LeftToRight : FlowDirection.RightToLeft;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        UseLayoutRounding = true;
        ThemeManager.AttachWindow(this);

        var layout = DialogLayout.Create(Title, L(
            "اختر مجموعة ثم حدّد النصوص التي تريد تغيير عرضها عند البناء. تبقى الترجمة المحفوظة وكل النصوص الأخرى كما هي.",
            "Choose a group and select lines to customize at build time. Saved translations and all other lines stay unchanged."));
        var footer = DialogLayout.AddFooter(layout);
        treatment.ItemsSource = new[] { UnrealDisplayMode.Shape, UnrealDisplayMode.Logical,
            UnrealDisplayMode.AnchorLeft, UnrealDisplayMode.Inherit }.Select(m => new ModeOption(m, Label(m))).ToList();
        footer.Children.Add(new TextBlock
        {
            Text = L("طريقة العرض", "Display mode"), VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        });
        treatment.Margin = new Thickness(0, 0, 12, 0);
        AutomationProperties.SetName(treatment, L("طريقة العرض", "Display mode"));
        footer.Children.Add(treatment);
        apply.SetResourceReference(StyleProperty, "PrimaryButtonStyle");
        footer.Children.Add(apply);
        footer.Children.Add(DialogLayout.CancelButton());

        var options = new List<GroupOption>();
        if (editorIds.Count > 0) options.Add(new(UnrealTextGroup.EditorSelection, L("المحدّد في المحرر", "Editor selection")));
        options.Add(new(UnrealTextGroup.Animated, L("نصوص متحرّكة محتملة", "Possible animated text")));
        options.Add(new(UnrealTextGroup.RichText, L("نصوص بوسوم تنسيق", "Rich text")));
        options.Add(new(UnrealTextGroup.Interface, L("قوائم وواجهة مستخدم محتملة", "Likely menus and UI")));
        options.Add(new(UnrealTextGroup.Other, L("نصوص خارج الحوارات", "Outside dialogue")));
        options.Add(new(UnrealTextGroup.Quoted, L("نصوص مقتبسة خارج الحوارات", "Quoted text outside dialogue")));
        void AddDetectionGroup(UnrealTextGroup kind, string label) =>
            options.Add(new(kind, $"{label} ({catalog.Group(kind).Count():N0})"));
        AddDetectionGroup(UnrealTextGroup.DetectedCalls, L("مكالمات مكتشفة", "Detected calls"));
        AddDetectionGroup(UnrealTextGroup.DetectedSpeakers, L("أسماء مكتشفة", "Detected names"));
        AddDetectionGroup(UnrealTextGroup.ReviewCalls, L("مكالمات للمراجعة", "Review calls"));
        AddDetectionGroup(UnrealTextGroup.ReviewSpeakers, L("أسماء للمراجعة", "Review names"));
        options.Add(new(UnrealTextGroup.Speakers, L("أسماء المتحدثين المعروفة", "Recognized speaker names")));
        options.Add(new(UnrealTextGroup.Dialogue, L("الحوارات ومعاينة الترجمة", "Dialogue and subtitle preview")));
        options.Add(new(UnrealTextGroup.Customized, L("النصوص المخصّصة", "Customized lines")));
        group.ItemsSource = options;

        var filters = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        void AddField(Control control, string label, double width)
        {
            AutomationProperties.SetName(control, label);
            var field = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
            var title = new TextBlock { Text = label, FontSize = 12, Margin = new Thickness(0, 0, 0, 4) };
            title.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            field.Children.Add(title);
            field.Children.Add(control);
            Grid.SetColumn(field, filters.ColumnDefinitions.Count);
            filters.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width, GridUnitType.Star) });
            filters.Children.Add(field);
        }
        AddField(group, L("المجموعة", "Group"), 1.2);
        AddField(table, L("مساحة الأسماء", "Namespace"), 1);
        AddField(search, L("بحث في الأصل أو الترجمة أو السياق", "Search source, translation or context"), 1.35);
        Grid.SetColumn(exact, filters.ColumnDefinitions.Count);
        filters.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        exact.ToolTip = L("مطابقة النص الأصلي أو الترجمة بالكامل فقط", "Match the full source or translation only");
        exact.Margin = new Thickness(0, 20, 0, 0);
        filters.Children.Add(exact);
        DockPanel.SetDock(filters, Dock.Top);
        layout.Children.Add(filters);

        var status = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        all.Margin = new Thickness(0, 0, 16, 0);
        status.Children.Add(all);
        status.Children.Add(counts);
        DockPanel.SetDock(status, Dock.Top);
        layout.Children.Add(status);
        var hint = new TextBlock
        {
            Text = (catalog.AutoDetectActive ? L("الاكتشاف التجريبي مفعّل. ", "Experimental detection is on. ")
                : L("الاقتراحات تجريبية. المعالجة التلقائية متوقفة. ", "Suggestions are experimental. Automatic processing is off. "))
                + L("مرّر المؤشر فوق حالة العرض لمعرفة السبب. لاعتماد مجموعة اختر «كل نتائج البحث» ثم «تشكيل مسبق». «إعداد المشروع» يلغي التخصيص.",
                    "Hover over the display status for details. To approve a group, select All matching rows and Pre-shape. Project default clears overrides."),
            TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 8, 0, 0)
        };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        DockPanel.SetDock(hint, Dock.Bottom);
        layout.Children.Add(hint);
        AddColumn(L("الأصل", "Source"), "Row.Source", 1.35, FlowDirection.LeftToRight);
        AddColumn(L("الترجمة", "Translation"), "Row.Target", 1.5, FlowDirection.RightToLeft);
        AddColumn(L("السياق", "Context"), "Row.Context", 0.9, FlowDirection.LeftToRight);
        AddColumn(L("الملف", "File"), "Row.Path", 0.8, FlowDirection.LeftToRight, "Resource");
        AddColumn(L("حالة العرض", "Display status"), "ModeLabel", 0.95, FlowDirection, "Reason");
        AutomationProperties.SetName(grid, L("نصوص المجموعة", "Group lines"));
        layout.Children.Add(grid);
        Content = layout;

        group.SelectionChanged += (_, _) => ChangeGroup();

        exact.Click += (_, _) => Filter();
        search.TextChanged += (_, _) => Filter();
        all.Click += (_, _) =>
        {
            grid.UnselectAll();
            UpdateCount();
        };
        grid.SelectionChanged += (_, _) =>
        {
            if (grid.SelectedItems.Count > 0) all.IsChecked = false;
            UpdateCount();
        };
        treatment.SelectionChanged += (_, _) => UpdateCount();
        apply.Click += (_, _) => Confirm();
        group.SelectedIndex = 0;
    }

    private void AddColumn(string heading, string path, double width, FlowDirection direction, string? tooltip = null)
    {
        var style = new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        style.Setters.Add(new Setter(VerticalAlignmentProperty, VerticalAlignment.Center));
        style.Setters.Add(new Setter(FlowDirectionProperty, direction));
        style.Setters.Add(new Setter(TextBlock.PaddingProperty, new Thickness(7, 0, 7, 0)));
        style.Setters.Add(new Setter(ToolTipProperty, new Binding(tooltip ?? path)));
        grid.Columns.Add(new DataGridTextColumn
        {
            Header = heading, Binding = new Binding(path), Width = new DataGridLength(width, DataGridLengthUnitType.Star),
            ElementStyle = style
        });
    }

    private static string Label(UnrealDisplayMode mode) => mode switch
    {
        UnrealDisplayMode.Shape => L("تشكيل مسبق", "Pre-shape"),
        UnrealDisplayMode.Logical => L("منطقي بلا علامات", "Logical, no marks"),
        UnrealDisplayMode.AnchorLeft => L("تثبيت لليسار", "Anchor left"),
        _ => L("إعداد المشروع", "Project default")
    };

    private string Status(UnrealDisplayRow row)
    {
        if (row.Treatment != UnrealDisplayMode.Inherit || row.Detection == null) return Label(row.Treatment);
        if (row.Detection.Confidence == UnrealDetectionConfidence.Review) return L("للمراجعة", "For review");
        return catalog.AutoDetectActive && ArabicTextEngine.HasArabic(row.Target)
            ? L("تشكيل تلقائي", "Auto pre-shape") : L("تطابق قوي", "Strong match");
    }

    private void ChangeGroup()
    {
        if (group.SelectedItem is not GroupOption option) return;
        groupRows = catalog.Group(option.Group, editorIds).ToArray();
        var tables = new List<TableOption> { new(null, L("كل المساحات", "All namespaces")) };
        tables.AddRange(groupRows.Select(r => r.Table).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Select(name => new TableOption(name, name.Length == 0 ? L("بلا مساحة أسماء", "No namespace") : name)));
        // Equal namespace lists can preserve the selection without raising SelectionChanged.
        table.SelectionChanged -= OnTableChanged;
        table.ItemsSource = tables;
        table.SelectedIndex = 0;
        table.SelectionChanged += OnTableChanged;
        Filter();
        if (option.Group == UnrealTextGroup.EditorSelection) all.IsChecked = true;
        UpdateCount();
    }

    private void OnTableChanged(object sender, SelectionChangedEventArgs e) => Filter();

    private void Filter()
    {
        if (table.SelectedItem is not TableOption option) return;
        string query = search.Text.Trim();
        AutomationProperties.SetName(search, exact.IsChecked == true
            ? L("مطابقة تامة للأصل أو الترجمة", "Exact source or translation")
            : L("بحث في الأصل أو الترجمة أو السياق", "Search source, translation or context"));
        bool matchExactly = exact.IsChecked == true;
        all.IsChecked = false;
        grid.UnselectAll();
        visible = groupRows.Where(r => UnrealDisplayCatalog.Matches(r, option.Namespace, query, matchExactly))
            .Select(row => new Entry(row, Status(row))).ToArray();
        grid.ItemsSource = visible;
        UpdateCount();
    }

    private void UpdateCount()
    {
        int n = all.IsChecked == true ? visible.Length : grid.SelectedItems.Count;
        counts.Text = L($"{visible.Length:N0} نتيجة   ·   المحدّد {n:N0}", $"{visible.Length:N0} results   ·   {n:N0} selected");
        apply.IsEnabled = n > 0 && treatment.SelectedItem is ModeOption;
    }

    private void Confirm()
    {
        if (treatment.SelectedItem is not ModeOption mode) return;
        var chosen = all.IsChecked == true ? visible : grid.SelectedItems.Cast<Entry>().ToArray();
        if (chosen.Length == 0) return;
        int protectedCount = chosen.Count(entry => entry.Row.AutomaticSubtitle);
        string warning = protectedCount == 0 ? "" : L(
            $"\nيشمل التحديد {protectedCount:N0} من الحوارات أو الأسماء أو نصوص المعاينة. قد يتغيّر عرضها.",
            $"\nThis includes {protectedCount:N0} dialogue, speaker or preview rows. Their display may change.");
        if (chosen.Length > 1 || protectedCount > 0)
        {
            string question = L($"تطبيق «{mode.Label}» على {chosen.Length:N0} نص؟",
                $"Apply “{mode.Label}” to {chosen.Length:N0} lines?");
            if (MessageBox.Show(this, question + warning, Title, MessageBoxButton.YesNo,
                    MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        }
        SelectedIds = chosen.Select(e => e.Row.Id).ToArray();
        Treatment = mode.Mode;
        DialogResult = true;
    }
}
