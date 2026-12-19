using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Locara.Core;

namespace Locara.Desktop;

internal sealed class ReviewExchangeWindow : Window
{
    private sealed class IssueConverter : IValueConverter
    {
        public object Convert(object value, Type type, object parameter, System.Globalization.CultureInfo culture) =>
            StudioStrings.Diagnostic(value as string ?? "");

        public object ConvertBack(object value, Type type, object parameter, System.Globalization.CultureInfo culture) =>
            Binding.DoNothing;
    }

    internal int SelectedIndex { get; private set; } = -1;
    internal bool OpenAllNotesFilter { get; private set; }
    internal bool ApplyValidSuggestions { get; private set; }

    internal ReviewExchangeWindow(IReadOnlyList<ReviewChange> changes, bool notes = false, int validSuggestionsCount = 0, bool canMutate = true)
    {
        Title = notes ? StudioStrings.L("ملاحظات التدقيق", "Review notes") : StudioStrings.L("مراجعة تغييرات CSV", "Review CSV changes");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FlowDirection = StudioStrings.English ? FlowDirection.LeftToRight : FlowDirection.RightToLeft;
        UseLayoutRounding = true;
        Width = 1080;
        Height = 620;
        MinWidth = 680;
        ThemeManager.AttachWindow(this);

        var layout = DialogLayout.Create(Title, notes
            ? StudioStrings.L("اختر سطراً لفتح ملاحظة المدقّق في المحرّر.", "Select a line to open its review note in the editor.")
            : StudioStrings.L("راجع المقترحات وحدّد السطور التي تريد حفظها كمسودات.", "Review suggestions and choose lines to save as drafts."));
        int blocked = changes.Count(change => change.Issue.Length > 0);
        var summary = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
        if (notes)
            DialogLayout.SetMetrics(summary, (StudioStrings.L("سطور بملاحظات", "Lines with notes"), changes.Count.ToString("N0")));
        else
            DialogLayout.SetMetrics(summary, (StudioStrings.L("تغييرات قابلة للتطبيق", "Eligible changes"), (changes.Count - blocked).ToString("N0")),
                (StudioStrings.L("تحتاج إلى مراجعة", "Needs review"), blocked.ToString("N0")));
        DockPanel.SetDock(summary, Dock.Top);
        layout.Children.Add(summary);

        var rows = new DataGrid { AutoGenerateColumns = false, CanUserAddRows = false, RowHeight = 40, ItemsSource = changes };
        var apply = new Button
        {
            Content = notes ? StudioStrings.L("فتح السطر في المحرّر", "Open line in editor") : StudioStrings.L("حفظ المحدد كمسودات", "Save selected as drafts"),
            IsEnabled = !notes && blocked < changes.Count
        };
        apply.SetResourceReference(StyleProperty, "PrimaryButtonStyle");
        if (notes)
        {
            rows.SelectionMode = DataGridSelectionMode.Single;
            rows.CanUserSortColumns = false;
            rows.SelectionChanged += (_, _) => apply.IsEnabled = rows.SelectedIndex >= 0;
        }
        apply.Click += (_, _) =>
        {
            rows.CommitEdit(DataGridEditingUnit.Cell, true);
            rows.CommitEdit(DataGridEditingUnit.Row, true);
            SelectedIndex = rows.SelectedIndex;
            DialogResult = true;
        };
        var actions = DialogLayout.AddFooter(layout);
        actions.Children.Add(apply);
        if (notes)
        {
            var openAllBtn = new Button
            {
                Content = StudioStrings.L("عرض الكل في فلتر المحرّر", "Show all in editor filter"),
                IsEnabled = changes.Any(c => !string.IsNullOrEmpty(c.Source))
            };
            openAllBtn.Click += (_, _) =>
            {
                OpenAllNotesFilter = true;
                DialogResult = true;
            };
            actions.Children.Add(openAllBtn);

            if (validSuggestionsCount > 0 && canMutate)
            {
                var applyValidBtn = new Button
                {
                    Content = (StudioStrings.English ? $"Apply valid suggestions ({validSuggestionsCount:N0})" : $"تطبيق المقترحات السليمة ({validSuggestionsCount:N0})")
                };
                applyValidBtn.Click += (_, _) =>
                {
                    ApplyValidSuggestions = true;
                    DialogResult = true;
                };
                actions.Children.Add(applyValidBtn);
            }
        }
        actions.Children.Add(DialogLayout.CancelButton());

        if (!notes) rows.Columns.Add(new DataGridCheckBoxColumn { Header = StudioStrings.L("تطبيق", "Apply"), Binding = new Binding(nameof(ReviewChange.Include)), Width = 62 });
        foreach (var (title, property) in new[]
        {
            (StudioStrings.L("الأصل", "Original"), nameof(ReviewChange.Source)), (StudioStrings.L("المسودة الحالية", "Current draft"), nameof(ReviewChange.Current)),
            (StudioStrings.L("المقترح", "Proposed"), nameof(ReviewChange.Proposed)), (StudioStrings.L("التنبيه", "Warning"), nameof(ReviewChange.Issue))
        })
        {
            var column = new DataGridTextColumn
            {
                Header = title, Binding = new Binding(property)
                {
                    Converter = property == nameof(ReviewChange.Issue) ? new IssueConverter() : null
                }, IsReadOnly = true, Width = new DataGridLength(1, DataGridLengthUnitType.Star)
            };
            if (property == nameof(ReviewChange.Source)) column.ElementStyle = DialogLayout.SourceCellStyle();
            if (property is nameof(ReviewChange.Current) or nameof(ReviewChange.Proposed))
            {
                column.ElementStyle = new Style(typeof(TextBlock));
                column.ElementStyle.Setters.Add(new Setter(FlowDirectionProperty, FlowDirection.RightToLeft));
            }
            rows.Columns.Add(column);
        }
        layout.Children.Add(rows);
        Content = layout;
    }
}
