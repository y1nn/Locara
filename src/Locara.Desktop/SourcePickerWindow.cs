using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;

namespace Locara.Desktop;

internal sealed class SourcePickerWindow : Window
{
    internal object? Selected => items.SelectedItem;
    private readonly ListBox items = new();

    internal SourcePickerWindow(string title, System.Collections.IEnumerable choices, string displayProperty, object? initial = null)
    {
        Title = title;
        Width = 780;
        Height = 520;
        MinWidth = 480;
        MinHeight = 320;
        FlowDirection = StudioStrings.English ? FlowDirection.LeftToRight : FlowDirection.RightToLeft;
        UseLayoutRounding = true;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ThemeManager.AttachWindow(this);

        var layout = DialogLayout.Create(Title, StudioStrings.L("ابحث بالاسم ثم اختر العنصر المطلوب.", "Search by name, then choose an item."));

        var search = new TextBox { ToolTip = StudioStrings.L("ابحث بالاسم…", "Search by name…") };
        System.Windows.Automation.AutomationProperties.SetName(search, StudioStrings.L("بحث", "Search"));
        search.Margin = new Thickness(0, 0, 0, 10);
        DockPanel.SetDock(search, Dock.Top);
        layout.Children.Add(search);

        var actions = DialogLayout.AddFooter(layout);
        var confirm = new Button
        {
            Content = StudioStrings.L("اختيار المحدد", "Use selection"),
            IsDefault = true,
            IsEnabled = false
        };
        confirm.SetResourceReference(StyleProperty, "PrimaryButtonStyle");
        confirm.Click += (_, _) => DialogResult = true;
        actions.Children.Add(confirm);
        actions.Children.Add(DialogLayout.CancelButton());

        items.FlowDirection = FlowDirection.LeftToRight;
        items.SetResourceReference(FontFamilyProperty, "MonoFont");
        items.DisplayMemberPath = displayProperty;
        items.ItemsSource = choices;
        items.SelectionChanged += (_, _) => confirm.IsEnabled = items.SelectedItem != null;
        items.MouseDoubleClick += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(items, source) is ListBoxItem)
                DialogResult = true;
        };
        var view = CollectionViewSource.GetDefaultView(choices);
        search.TextChanged += (_, _) =>
        {
            string query = search.Text.Trim();
            view.Filter = query.Length == 0 ? null : item => DisplayText(item).Contains(query, StringComparison.CurrentCultureIgnoreCase);
            if (items.SelectedIndex < 0 && items.Items.Count == 1) items.SelectedIndex = 0;
        };
        items.SelectedItem = initial;
        layout.Children.Add(items);
        Content = layout;
        Loaded += (_, _) => search.Focus();
    }

    private static string DisplayText(object item) => item switch
    {
        Core.SteamGame game => game.Display,
        Core.LanguageSource source => source.Display,
        _ => item.ToString() ?? ""
    };
}

internal static class DialogLayout
{
    internal static DockPanel Create(string title, string subtitle)
    {
        var layout = new DockPanel { Margin = new Thickness(20, 18, 20, 18) };
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
        header.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeights.Bold });
        var hint = new TextBlock { Text = subtitle, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        header.Children.Add(hint);
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);
        return layout;
    }

    internal static WrapPanel AddFooter(DockPanel layout)
    {
        var actions = new WrapPanel();
        var divider = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            Margin = new Thickness(0, 12, 0, 0),
            Padding = new Thickness(0, 12, 0, 0),
            Child = actions
        };
        divider.SetResourceReference(Border.BorderBrushProperty, "BorderSubtle");
        DockPanel.SetDock(divider, Dock.Bottom);
        layout.Children.Add(divider);
        return actions;
    }

    internal static Button CancelButton()
    {
        var cancel = new Button { Content = StudioStrings.L("إلغاء", "Cancel"), IsCancel = true };
        cancel.SetResourceReference(FrameworkElement.StyleProperty, "GhostButtonStyle");
        return cancel;
    }

    internal static void SetMetrics(TextBlock text, params (string Label, string Value)[] metrics)
    {
        text.Inlines.Clear();
        foreach (var (label, value) in metrics)
        {
            if (text.Inlines.Count > 0) text.Inlines.Add("   ·   ");
            text.Inlines.Add(label + " ");
            var run = new Run(value) { FlowDirection = FlowDirection.LeftToRight };
            run.SetResourceReference(TextElement.FontFamilyProperty, "MonoFont");
            Typography.SetNumeralAlignment(run, FontNumeralAlignment.Tabular);
            text.Inlines.Add(run);
        }
    }

    internal static Style SourceCellStyle()
    {
        var style = new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(TextBlock.FontFamilyProperty, new DynamicResourceExtension("MonoFont")));
        style.Setters.Add(new Setter(Typography.NumeralAlignmentProperty, FontNumeralAlignment.Tabular));
        style.Setters.Add(new Setter(FrameworkElement.FlowDirectionProperty, FlowDirection.LeftToRight));
        style.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));
        style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        style.Setters.Add(new Setter(TextBlock.PaddingProperty, new Thickness(8, 0, 8, 0)));
        return style;
    }
}
