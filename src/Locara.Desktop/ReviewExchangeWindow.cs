using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Locara.Core;

namespace Locara.Desktop;

internal sealed class ReviewExchangeWindow : Window
{
    internal int SelectedIndex { get; private set; } = -1;
    internal bool OpenAllNotesFilter { get; private set; }
    internal bool ApplyValidSuggestions { get; private set; }

    internal ReviewExchangeWindow(IReadOnlyList<ReviewChange> changes, bool notes = false, int validSuggestionsCount = 0, bool canMutate = true)
    {
        Title = notes ? "ملاحظات التدقيق" : "مراجعة تغييرات CSV";
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FlowDirection = FlowDirection.RightToLeft;
        UseLayoutRounding = true;
        Width = 1080;
        Height = 620;
        MinWidth = 680;
        ThemeManager.AttachWindow(this);

        var layout = DialogLayout.Create(Title, notes
            ? "اختر سطراً لفتح ملاحظة المدقّق في المحرّر."
            : "راجع المقترحات وحدّد السطور التي تريد حفظها كمسودات.");
        int blocked = changes.Count(change => change.Issue.Length > 0);
        var summary = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
        if (notes)
            DialogLayout.SetMetrics(summary, ("سطور بملاحظات", changes.Count.ToString("N0")));
        else
            DialogLayout.SetMetrics(summary, ("تغييرات قابلة للتطبيق", (changes.Count - blocked).ToString("N0")),
                ("تحتاج إلى مراجعة", blocked.ToString("N0")));
        DockPanel.SetDock(summary, Dock.Top);
        layout.Children.Add(summary);

        var rows = new DataGrid { AutoGenerateColumns = false, CanUserAddRows = false, RowHeight = 40, ItemsSource = changes };
        var apply = new Button
        {
            Content = notes ? "فتح السطر في المحرّر" : "حفظ المحدد كمسودات",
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
                Content = "عرض الكل في فلتر المحرّر",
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
                    Content = $"تطبيق المقترحات السليمة ({validSuggestionsCount:N0})"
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

        if (!notes) rows.Columns.Add(new DataGridCheckBoxColumn { Header = "تطبيق", Binding = new Binding(nameof(ReviewChange.Include)), Width = 62 });
        foreach (var (title, property) in new[]
        {
            ("الأصل", nameof(ReviewChange.Source)), ("المسودة الحالية", nameof(ReviewChange.Current)),
            ("المقترح", nameof(ReviewChange.Proposed)), ("التنبيه", nameof(ReviewChange.Issue))
        })
        {
            var column = new DataGridTextColumn
            {
                Header = title, Binding = new Binding(property), IsReadOnly = true, Width = new DataGridLength(1, DataGridLengthUnitType.Star)
            };
            if (property == nameof(ReviewChange.Source)) column.ElementStyle = DialogLayout.SourceCellStyle();
            rows.Columns.Add(column);
        }
        layout.Children.Add(rows);
        Content = layout;
    }
}
