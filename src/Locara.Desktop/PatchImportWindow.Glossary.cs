using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Locara.Core;

namespace Locara.Desktop;

internal sealed partial class PatchImportWindow
{
    private sealed class GlossaryRowView(GlossaryImportEntry entry)
    {
        public string Source => entry.Source;
        public string ExistingTarget => entry.ExistingTarget;
        public string Target => entry.Target;
        public GlossaryEntryState State => entry.State;
        public string Note => StudioStrings.Diagnostic(entry.Note);

        public string StateLabel => entry.State switch
        {
            GlossaryEntryState.New => StudioStrings.L("جديد", "New"),
            GlossaryEntryState.Identical => StudioStrings.L("مطابق", "Match"),
            GlossaryEntryState.Conflict => StudioStrings.L("تعارض", "Conflict"),
            GlossaryEntryState.DuplicateInFile => StudioStrings.L("مكرر بالملف", "Duplicate in file"),
            _ => StudioStrings.L("غير صالح", "Invalid")
        };
    }

    internal PatchImportWindow(GlossaryImportPreview preview)
    {
        ArgumentNullException.ThrowIfNull(preview);
        ConfigureWindow(StudioStrings.L("معاينة استيراد القاموس", "Preview glossary import"), 980, 620, 680, 420);

        var layout = DialogLayout.Create(Title, StudioStrings.L("اختر طريقة دمج المصطلحات بعد مراجعة الترجمات الحالية والمستوردة.", "Compare current and imported translations, then choose how to merge terms."));

        var summaryText = new TextBlock
        {
            FontWeight = FontWeights.Medium,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13
        };
        var modeHint = new TextBlock
        {
            Margin = new Thickness(0, 6, 0, 0),
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12
        };
        modeHint.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");

        var addMissingRadio = new RadioButton
        {
            Content = StudioStrings.L("إضافة الجديد فقط", "Add new terms only"),
            IsChecked = true,
            GroupName = "GlossaryImportMode",
            Margin = new Thickness(0, 0, 6, 0)
        };
        var overwriteRadio = new RadioButton
        {
            Content = StudioStrings.L("تحديث المصطلحات المتعارضة", "Update conflicting terms"),
            GroupName = "GlossaryImportMode"
        };
        addMissingRadio.SetResourceReference(StyleProperty, "SegmentedRadioStyle");
        overwriteRadio.SetResourceReference(StyleProperty, "SegmentedRadioStyle");
        var modePanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 10, 0, 0)
        };
        modePanel.Children.Add(addMissingRadio);
        modePanel.Children.Add(overwriteRadio);

        var headerStack = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        headerStack.Children.Add(summaryText);
        headerStack.Children.Add(modeHint);
        headerStack.Children.Add(modePanel);

        DockPanel.SetDock(headerStack, Dock.Top);
        layout.Children.Add(headerStack);

        var applyButton = new Button
        {
            Content = StudioStrings.L("استيراد القاموس", "Import glossary"),
            IsDefault = true
        };
        applyButton.SetResourceReference(StyleProperty, "PrimaryButtonStyle");
        applyButton.Click += (_, _) => DialogResult = true;

        var actions = DialogLayout.AddFooter(layout);
        actions.Children.Add(applyButton);
        actions.Children.Add(DialogLayout.CancelButton());

        void RefreshGlossaryState()
        {
            SelectedGlossaryMode = overwriteRadio.IsChecked == true
                ? GlossaryImportMode.OverwriteExisting
                : GlossaryImportMode.AddMissingOnly;

            int applicable = preview.NewCount
                + (SelectedGlossaryMode == GlossaryImportMode.OverwriteExisting ? preview.ConflictCount : 0);

            DialogLayout.SetMetrics(summaryText,
                (StudioStrings.L("المصدر", "Source"), preview.SourceFormat.ToUpperInvariant()),
                (StudioStrings.L("جديد", "New"), Count(preview.NewCount)),
                (StudioStrings.L("تعارض", "Conflict"), Count(preview.ConflictCount)),
                (StudioStrings.L("مطابق", "Match"), Count(preview.IdenticalCount)),
                (StudioStrings.L("مكرر", "Duplicate"), Count(preview.DuplicateCount)),
                (StudioStrings.L("غير صالح", "Invalid"), Count(preview.InvalidCount)));

            modeHint.Text = SelectedGlossaryMode == GlossaryImportMode.OverwriteExisting
                ? (StudioStrings.English ? $"Add {preview.NewCount:N0} new terms and update {preview.ConflictCount:N0} conflicts." : $"سيُضاف {preview.NewCount:N0} مصطلح جديد ويُحدَّث {preview.ConflictCount:N0} مصطلح متعارض.")
                : (StudioStrings.English ? $"Add {preview.NewCount:N0} new terms and keep {preview.ConflictCount:N0} conflicting terms unchanged." : $"سيُضاف {preview.NewCount:N0} مصطلح جديد فقط مع الإبقاء على {preview.ConflictCount:N0} مصطلح متعارض كما هو.");

            applyButton.IsEnabled = applicable > 0;
            applyButton.Content = applicable > 0
                ? (StudioStrings.English ? $"Import {applicable:N0} terms" : $"استيراد ({applicable:N0} مصطلح)")
                : StudioStrings.L("لا توجد مصطلحات للاستيراد", "No terms to import");
        }

        addMissingRadio.Checked += (_, _) => RefreshGlossaryState();
        overwriteRadio.Checked += (_, _) => RefreshGlossaryState();
        RefreshGlossaryState();

        var grid = new DataGrid
        {
            AutoGenerateColumns = false,
            CanUserAddRows = false,
            IsReadOnly = true,
            RowHeight = 38,
            ItemsSource = preview.Entries.Select(entry => new GlossaryRowView(entry)).ToList()
        };

        grid.Columns.Add(new DataGridTextColumn
        {
            Header = StudioStrings.L("المصطلح", "Term"),
            Binding = new Binding(nameof(GlossaryRowView.Source)),
            Width = new DataGridLength(1.1, DataGridLengthUnitType.Star),
            ElementStyle = DialogLayout.SourceCellStyle()
        });
        grid.Columns.Add(new DataGridTextColumn
        {
            Header = StudioStrings.L("الترجمة الحالية", "Current translation"),
            Binding = new Binding(nameof(GlossaryRowView.ExistingTarget)),
            Width = new DataGridLength(1.0, DataGridLengthUnitType.Star),
            ElementStyle = CreateCellStyle()
        });
        grid.Columns.Add(new DataGridTextColumn
        {
            Header = StudioStrings.L("الترجمة المستوردة", "Imported translation"),
            Binding = new Binding(nameof(GlossaryRowView.Target)),
            Width = new DataGridLength(1.0, DataGridLengthUnitType.Star),
            ElementStyle = CreateCellStyle()
        });
        grid.Columns.Add(new DataGridTextColumn
        {
            Header = StudioStrings.L("الحالة", "Status"),
            Binding = new Binding(nameof(GlossaryRowView.StateLabel)),
            Width = 115,
            ElementStyle = CreateGlossaryStateStyle()
        });
        grid.Columns.Add(new DataGridTextColumn
        {
            Header = StudioStrings.L("ملاحظة", "Note"),
            Binding = new Binding(nameof(GlossaryRowView.Note)),
            Width = new DataGridLength(1.3, DataGridLengthUnitType.Star),
            ElementStyle = CreateCellStyle(arabic: false)
        });

        layout.Children.Add(grid);
        Content = layout;
    }
}
