using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;

namespace Locara.Desktop;

internal static class DialogUiHelpers
{
    internal static DataTrigger CreateColorTrigger(string propertyName, object matchValue, string resourceKey)
    {
        var trigger = new DataTrigger
        {
            Binding = new Binding(propertyName),
            Value = matchValue
        };
        trigger.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension(resourceKey)));
        return trigger;
    }

    internal static Style CreateTextCellStyle(bool arabic = true)
    {
        var style = new Style(typeof(TextBlock));
        if (arabic) style.Setters.Add(new Setter(FrameworkElement.FlowDirectionProperty, FlowDirection.RightToLeft));
        style.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));
        style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        style.Setters.Add(new Setter(TextBlock.PaddingProperty, new Thickness(8, 0, 8, 0)));
        return style;
    }

    internal static void ConfigureToolWindow(Window window, Window owner, string title, string id, Panel panel, double width = 660, double height = 540)
    {
        window.Owner = owner;
        window.Title = title;
        window.Width = width;
        window.Height = height;
        window.MinWidth = 390;
        window.MinHeight = 340;
        window.FlowDirection = owner.FlowDirection;
        window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        window.Content = new ScrollViewer
        {
            Content = panel,
            Padding = new Thickness(20),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        AutomationProperties.SetAutomationId(window, id);
        ThemeManager.AttachWindow(window);
    }

    internal static Window CreateToolWindow(Window owner, string title, string id, Panel panel, double width = 660, double height = 540)
    {
        var window = new Window();
        ConfigureToolWindow(window, owner, title, id, panel, width, height);
        return window;
    }

    internal static TextBlock CreateToolText(string value) => new()
    {
        Text = value,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 4, 0, 8)
    };

    internal static Button CreateToolButton(string value, string id, RoutedEventHandler action)
    {
        var button = new Button { Content = value, Margin = new Thickness(0, 4, 6, 4) };
        AutomationProperties.SetAutomationId(button, id);
        button.Click += action;
        return button;
    }
}
