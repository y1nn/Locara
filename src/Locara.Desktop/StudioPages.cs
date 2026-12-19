using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace Locara.Desktop;

// The stage selector lives in the title bar. The template renders a content presenter
// without tab headers, so a normal TabControl peer reports an empty tab list to UIA.
public sealed class StudioPages : TabControl
{
    protected override AutomationPeer OnCreateAutomationPeer() => new ContentPeer(this);

    private sealed class ContentPeer(StudioPages owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Pane;
        protected override string GetClassNameCore() => nameof(StudioPages);
        protected override string GetNameCore() => ((Owner as StudioPages)?.SelectedItem as TabItem)?.Header?.ToString() ?? "";
    }
}
