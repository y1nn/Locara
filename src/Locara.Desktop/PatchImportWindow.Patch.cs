using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Locara.Core;

namespace Locara.Desktop;

internal sealed partial class PatchImportWindow
{
    private sealed class PatchRowView(PatchImportEntry entry, Action onToggle) : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        public PatchImportEntry Entry { get; } = entry;
        public bool CanInclude => Entry.Status == PatchEntryStatus.Ready;
        public string Path => Entry.Path;
        public string Source => Entry.Source;
        public string CurrentTarget => Entry.CurrentTarget;
        public string ProposedTarget => Entry.ProposedTarget;
        public PatchEntryStatus Status => Entry.Status;
        public string Issue => StudioStrings.Diagnostic(Entry.Issue);

        public bool Include
        {
            get => Entry.Include;
            set
            {
                bool effective = CanInclude && value;
                if (Entry.Include == effective) return;
                Entry.Include = effective;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Include)));
                onToggle();
            }
        }

        public string StatusLabel => Entry.Status switch
        {
            PatchEntryStatus.Ready => StudioStrings.L("جاهز", "Ready"),
            PatchEntryStatus.SkippedExisting => StudioStrings.L("مترجم مسبقاً", "Already translated"),
            PatchEntryStatus.Identical => StudioStrings.L("مطابق", "Match"),
            PatchEntryStatus.TokenError => StudioStrings.L("خطأ رموز", "Placeholder error"),
            PatchEntryStatus.SourceMismatch => StudioStrings.L("تغيّر الأصل", "Source changed"),
            _ => StudioStrings.L("غير موجود", "Missing")
        };
    }

    internal PatchImportWindow(
        PatchImportPreview initialPreview,
        Func<PatchMergeMode, PatchImportPreview>? reloadPreview = null)
    {
        ArgumentNullException.ThrowIfNull(initialPreview);
        ConfigureWindow(StudioStrings.L("استيراد الترجمة", "Import translation"), 1120, 660, 740, 440);

        CurrentPatchPreview = initialPreview;
        SelectedPatchMode = initialPreview.Mode;

        var layout = DialogLayout.Create(Title, StudioStrings.L("ستُحفظ الترجمات للمراجعة في المشروع فقط. لن تتغيّر ملفات اللعبة.", "Imported text stays in the project for review. Game files are unchanged."));

        var summaryText = new TextBlock
        {
            FontWeight = FontWeights.Medium,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13
        };
        var metaText = new TextBlock
        {
            Margin = new Thickness(0, 4, 0, 0),
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12
        };
        metaText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");

        var fillEmptyRadio = new RadioButton
        {
            Content = StudioStrings.L("إضافة الترجمات الناقصة فقط", "Add missing translations only"),
            IsChecked = initialPreview.Mode == PatchMergeMode.FillEmptyOnly,
            GroupName = "PatchMergeMode",
            Margin = new Thickness(0, 0, 6, 0)
        };
        var updateAllRadio = new RadioButton
        {
            Content = StudioStrings.L("استبدال الترجمات الموجودة", "Replace existing translations"),
            IsChecked = initialPreview.Mode == PatchMergeMode.UpdateAll,
            GroupName = "PatchMergeMode"
        };
        fillEmptyRadio.SetResourceReference(StyleProperty, "SegmentedRadioStyle");
        updateAllRadio.SetResourceReference(StyleProperty, "SegmentedRadioStyle");
        if (reloadPreview == null)
        {
            fillEmptyRadio.IsEnabled = initialPreview.Mode == PatchMergeMode.FillEmptyOnly;
            updateAllRadio.IsEnabled = initialPreview.Mode == PatchMergeMode.UpdateAll;
            (fillEmptyRadio.IsEnabled ? updateAllRadio : fillEmptyRadio).Opacity = 0.5;
        }

        var modePanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 10, 0, 0)
        };
        modePanel.Children.Add(fillEmptyRadio);
        modePanel.Children.Add(updateAllRadio);

        var approveCheckBox = new CheckBox
        {
            Content = StudioStrings.L("اعتماد الترجمات المستوردة مباشرة", "Approve imported lines immediately"),
            IsChecked = false,
            Margin = new Thickness(0, 8, 0, 0)
        };
        approveCheckBox.Checked += (_, _) => ApproveImportedDirectly = true;
        approveCheckBox.Unchecked += (_, _) => ApproveImportedDirectly = false;

        var headerStack = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        headerStack.Children.Add(summaryText);
        headerStack.Children.Add(metaText);
        headerStack.Children.Add(modePanel);
        headerStack.Children.Add(new Expander
        {
            Header = StudioStrings.L("الخيارات المتقدمة", "Advanced options"),
            Content = approveCheckBox, IsExpanded = false, Margin = new Thickness(0, 8, 0, 0)
        });

        DockPanel.SetDock(headerStack, Dock.Top);
        layout.Children.Add(headerStack);

        var grid = new DataGrid
        {
            AutoGenerateColumns = false,
            CanUserAddRows = false,
            RowHeight = 40
        };

        var applyButton = new Button
        {
            Content = StudioStrings.L("تطبيق الحزمة", "Apply pack"),
            IsDefault = true
        };
        applyButton.SetResourceReference(StyleProperty, "PrimaryButtonStyle");
        applyButton.Click += (_, _) =>
        {
            grid.CommitEdit(DataGridEditingUnit.Cell, true);
            grid.CommitEdit(DataGridEditingUnit.Row, true);
            ApproveImportedDirectly = approveCheckBox.IsChecked == true;
            DialogResult = true;
        };

        var rowViews = new List<PatchRowView>();

        void UpdateApplyButton()
        {
            int selectedCount = rowViews.Count(row => row.Include && row.CanInclude);
            applyButton.IsEnabled = selectedCount > 0;
            applyButton.Content = selectedCount > 0
                ? (StudioStrings.English ? $"Apply selected ({selectedCount:N0} lines)" : $"تطبيق المحدد ({selectedCount:N0} سطر)")
                : StudioStrings.L("لا توجد سطور جاهزة للتطبيق", "No eligible lines");
        }

        void BindPreview(PatchImportPreview preview)
        {
            CurrentPatchPreview = preview;
            SelectedPatchMode = preview.Mode;

            int replacements = preview.Entries.Count(entry => entry.Status == PatchEntryStatus.Ready && entry.CurrentTarget.Length > 0);
            DialogLayout.SetMetrics(summaryText,
                (StudioStrings.L("ترجمات جديدة", "New translations"), Count(preview.ReadyCount - replacements)),
                (StudioStrings.L("مترجمة مسبقًا", "Already translated"), Count(preview.SkippedExistingCount + preview.IdenticalCount + replacements)),
                (StudioStrings.L("نصوص غير متوافقة", "Incompatible"), Count(preview.TokenErrorCount + preview.SourceMismatchCount + preview.NotFoundCount)));

            var metaParts = new List<string>();
            if (!string.IsNullOrWhiteSpace(preview.PatchEngine))
                metaParts.Add(StudioStrings.L("المحرك: ", "Engine · ") + preview.PatchEngine);
            if (!string.IsNullOrWhiteSpace(preview.PatchVersion))
                metaParts.Add(StudioStrings.L("إصدار Locara: ", "Locara version · ") + preview.PatchVersion);
            if (preview.ExportedAtUtc.HasValue)
                metaParts.Add(StudioStrings.L("تاريخ التصدير: ", "Export date · ") + preview.ExportedAtUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
            metaText.Text = string.Join("   ·   ", metaParts);

            rowViews = preview.Entries
                .Select(entry => new PatchRowView(entry, UpdateApplyButton))
                .ToList();
            grid.ItemsSource = rowViews;
            UpdateApplyButton();
        }

        void SwitchPatchMode(PatchMergeMode newMode)
        {
            if (reloadPreview == null || SelectedPatchMode == newMode)
                return;

            grid.CommitEdit(DataGridEditingUnit.Cell, true);
            grid.CommitEdit(DataGridEditingUnit.Row, true);
            try { BindPreview(reloadPreview(newMode)); }
            catch (Exception error)
            {
                fillEmptyRadio.IsChecked = SelectedPatchMode == PatchMergeMode.FillEmptyOnly;
                updateAllRadio.IsChecked = SelectedPatchMode == PatchMergeMode.UpdateAll;
                MessageBox.Show(this, StudioStrings.Error(error),
                    StudioStrings.L("تعذّر تحديث المعاينة", "Cannot refresh preview"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        fillEmptyRadio.Checked += (_, _) => SwitchPatchMode(PatchMergeMode.FillEmptyOnly);
        updateAllRadio.Checked += (_, _) => SwitchPatchMode(PatchMergeMode.UpdateAll);

        var selectReadyButton = new Button { Content = StudioStrings.L("تحديد الجاهز", "Select eligible") };
        selectReadyButton.Click += (_, _) =>
        {
            foreach (var row in rowViews)
                row.Include = row.CanInclude;
            UpdateApplyButton();
        };

        var clearAllButton = new Button { Content = StudioStrings.L("إلغاء التحديد", "Clear selection") };
        clearAllButton.Click += (_, _) =>
        {
            foreach (var row in rowViews)
                row.Include = false;
            UpdateApplyButton();
        };

        var actions = DialogLayout.AddFooter(layout);
        actions.Children.Add(applyButton);
        actions.Children.Add(selectReadyButton);
        actions.Children.Add(clearAllButton);
        actions.Children.Add(DialogLayout.CancelButton());

        var checkBoxStyle = new Style(typeof(CheckBox), (Style)FindResource(typeof(CheckBox)));
        checkBoxStyle.Setters.Add(new Setter(HorizontalAlignmentProperty, HorizontalAlignment.Center));
        checkBoxStyle.Setters.Add(new Setter(VerticalAlignmentProperty, VerticalAlignment.Center));
        var disableTrigger = new DataTrigger
        {
            Binding = new Binding(nameof(PatchRowView.CanInclude)),
            Value = false
        };
        disableTrigger.Setters.Add(new Setter(IsEnabledProperty, false));
        checkBoxStyle.Triggers.Add(disableTrigger);

        grid.Columns.Add(new DataGridCheckBoxColumn
        {
            Header = StudioStrings.L("تطبيق", "Apply"),
            Binding = new Binding(nameof(PatchRowView.Include)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
            Width = 60,
            ElementStyle = checkBoxStyle,
            EditingElementStyle = checkBoxStyle
        });
        grid.Columns.Add(new DataGridTextColumn
        {
            Header = StudioStrings.L("الملف", "File"),
            Binding = new Binding(nameof(PatchRowView.Path)),
            IsReadOnly = true,
            Width = new DataGridLength(0.9, DataGridLengthUnitType.Star),
            ElementStyle = DialogLayout.SourceCellStyle()
        });
        grid.Columns.Add(new DataGridTextColumn
        {
            Header = StudioStrings.L("الأصل", "Original"),
            Binding = new Binding(nameof(PatchRowView.Source)),
            IsReadOnly = true,
            Width = new DataGridLength(1.1, DataGridLengthUnitType.Star),
            ElementStyle = DialogLayout.SourceCellStyle()
        });
        grid.Columns.Add(new DataGridTextColumn
        {
            Header = StudioStrings.L("الحالي", "Current"),
            Binding = new Binding(nameof(PatchRowView.CurrentTarget)),
            IsReadOnly = true,
            Width = new DataGridLength(0.9, DataGridLengthUnitType.Star),
            ElementStyle = CreateCellStyle()
        });
        grid.Columns.Add(new DataGridTextColumn
        {
            Header = StudioStrings.L("المقترح", "Proposed"),
            Binding = new Binding(nameof(PatchRowView.ProposedTarget)),
            IsReadOnly = true,
            Width = new DataGridLength(1.1, DataGridLengthUnitType.Star),
            ElementStyle = CreateCellStyle()
        });
        grid.Columns.Add(new DataGridTextColumn
        {
            Header = StudioStrings.L("الحالة", "Status"),
            Binding = new Binding(nameof(PatchRowView.StatusLabel)),
            IsReadOnly = true,
            Width = 105,
            ElementStyle = CreatePatchStatusStyle()
        });
        grid.Columns.Add(new DataGridTextColumn
        {
            Header = StudioStrings.L("التنبيه", "Warning"),
            Binding = new Binding(nameof(PatchRowView.Issue)),
            IsReadOnly = true,
            Width = new DataGridLength(1.2, DataGridLengthUnitType.Star),
            ElementStyle = CreateCellStyle(arabic: false)
        });

        BindPreview(initialPreview);

        layout.Children.Add(grid);
        Content = layout;
    }
}
