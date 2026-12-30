using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Locara.Core;

namespace Locara.Desktop;

internal sealed partial class PatchImportWindow : Window
{
    public GlossaryImportMode SelectedGlossaryMode { get; private set; } = GlossaryImportMode.AddMissingOnly;
    public PatchMergeMode SelectedPatchMode { get; private set; } = PatchMergeMode.FillEmptyOnly;
    public bool ApproveImportedDirectly { get; private set; }
    public PatchImportPreview? CurrentPatchPreview { get; private set; }

    internal static GlossaryImportMode? ShowGlossaryPreview(Window? owner, GlossaryImportPreview preview)
    {
        var dialog = new PatchImportWindow(preview);
        if (owner != null)
            dialog.Owner = owner;
        return dialog.ShowDialog() == true ? dialog.SelectedGlossaryMode : null;
    }

    internal static (PatchImportPreview Preview, bool ApproveDirectly)? ShowPatchPreview(
        Window? owner,
        PatchImportPreview initialPreview,
        Func<PatchMergeMode, PatchImportPreview>? reloadPreview = null)
    {
        var dialog = new PatchImportWindow(initialPreview, reloadPreview);
        if (owner != null)
            dialog.Owner = owner;
        if (dialog.ShowDialog() == true && dialog.CurrentPatchPreview != null)
            return (dialog.CurrentPatchPreview, dialog.ApproveImportedDirectly);
        return null;
    }

    private void ConfigureWindow(string title, double width, double height, double minWidth, double minHeight)
    {
        Title = title;
        Width = width;
        Height = height;
        MinWidth = minWidth;
        MinHeight = minHeight;
        FlowDirection = StudioStrings.English ? FlowDirection.LeftToRight : FlowDirection.RightToLeft;
        UseLayoutRounding = true;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ThemeManager.AttachWindow(this);
    }

    private static string Count(int value) => value.ToString("N0", CultureInfo.InvariantCulture);

    private static Style CreateCellStyle(bool arabic = true) => DialogUiHelpers.CreateTextCellStyle(arabic);

    private static Style CreateGlossaryStateStyle()
    {
        var style = new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.Medium));
        style.Setters.Add(new Setter(VerticalAlignmentProperty, VerticalAlignment.Center));
        style.Setters.Add(new Setter(TextBlock.PaddingProperty, new Thickness(8, 0, 8, 0)));
        style.Triggers.Add(DialogUiHelpers.CreateColorTrigger(nameof(GlossaryRowView.State), GlossaryEntryState.New, "SuccessFg"));
        style.Triggers.Add(DialogUiHelpers.CreateColorTrigger(nameof(GlossaryRowView.State), GlossaryEntryState.Conflict, "WarningFg"));
        style.Triggers.Add(DialogUiHelpers.CreateColorTrigger(nameof(GlossaryRowView.State), GlossaryEntryState.Identical, "TextMuted"));
        style.Triggers.Add(DialogUiHelpers.CreateColorTrigger(nameof(GlossaryRowView.State), GlossaryEntryState.DuplicateInFile, "DangerFg"));
        style.Triggers.Add(DialogUiHelpers.CreateColorTrigger(nameof(GlossaryRowView.State), GlossaryEntryState.Invalid, "DangerFg"));
        return style;
    }

    private static Style CreatePatchStatusStyle()
    {
        var style = new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.Medium));
        style.Setters.Add(new Setter(VerticalAlignmentProperty, VerticalAlignment.Center));
        style.Setters.Add(new Setter(TextBlock.PaddingProperty, new Thickness(8, 0, 8, 0)));
        style.Triggers.Add(DialogUiHelpers.CreateColorTrigger(nameof(PatchRowView.Status), PatchEntryStatus.Ready, "SuccessFg"));
        style.Triggers.Add(DialogUiHelpers.CreateColorTrigger(nameof(PatchRowView.Status), PatchEntryStatus.SkippedExisting, "WarningFg"));
        style.Triggers.Add(DialogUiHelpers.CreateColorTrigger(nameof(PatchRowView.Status), PatchEntryStatus.Identical, "TextMuted"));
        style.Triggers.Add(DialogUiHelpers.CreateColorTrigger(nameof(PatchRowView.Status), PatchEntryStatus.TokenError, "DangerFg"));
        style.Triggers.Add(DialogUiHelpers.CreateColorTrigger(nameof(PatchRowView.Status), PatchEntryStatus.SourceMismatch, "DangerFg"));
        style.Triggers.Add(DialogUiHelpers.CreateColorTrigger(nameof(PatchRowView.Status), PatchEntryStatus.NotFound, "TextMuted"));
        return style;
    }
}
