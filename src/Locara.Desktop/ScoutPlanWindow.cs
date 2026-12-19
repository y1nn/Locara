using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Locara.Core;

namespace Locara.Desktop;

internal sealed class ScoutPlanWindow : Window
{
    private sealed class ScoutRow : INotifyPropertyChanged
    {
        private bool selected = true;
        public event PropertyChangedEventHandler? PropertyChanged;

        public string ClusterId { get; }
        public string GroupSummary { get; }
        public string ActionLabel { get; }
        public string Action { get; }
        public string FieldsSummary { get; }
        public string ConfidenceLabel { get; }
        public string Reason { get; }

        public bool Selected
        {
            get => selected;
            set
            {
                if (selected == value) return;
                selected = value;
                PropertyChanged?.Invoke(this, new(nameof(Selected)));
            }
        }

        public ScoutRow(ScoutClusterRecommendation rec, FileSchemaCluster cluster)
        {
            ClusterId = rec.ClusterId;
            GroupSummary = (StudioStrings.English ? $"{cluster.DirectoryGroup} [{cluster.Format}] · {cluster.FileCount:N0} files ({cluster.TotalUnits:N0} lines)" : $"{cluster.DirectoryGroup} [{cluster.Format}] · {cluster.FileCount:N0} ملف ({cluster.TotalUnits:N0} نص)");
            Action = rec.Action;
            ActionLabel = rec.Action switch
            {
                "include_all" => StudioStrings.L("تضمين الكل", "Include all"),
                "include_fields" => StudioStrings.L("حقول محددة فقط", "Selected fields only"),
                _ => StudioStrings.L("استبعاد", "Exclude")
            };
            FieldsSummary = rec.FieldPatterns.Count == 0 ? "—" : string.Join(StudioStrings.L("، ", ", "), rec.FieldPatterns);
            ConfidenceLabel = rec.Confidence switch
            {
                "high" => StudioStrings.L("عالية", "High"),
                "low" => StudioStrings.L("منخفضة", "Low"),
                _ => StudioStrings.L("متوسطة", "Medium")
            };
            Reason = rec.Reason;
        }
    }

    private readonly List<ScoutRow> rows;
    public HashSet<string> SelectedClusterIds =>
        rows.Where(r => r.Selected).Select(r => r.ClusterId).ToHashSet(StringComparer.Ordinal);

    internal ScoutPlanWindow(ScoutPlan plan)
    {
        Title = StudioStrings.L("خطة كشّاف الذكاء الاصطناعي (AI Localization Scout)", "AI Localization Scout plan");
        Width = 980;
        Height = 580;
        MinWidth = 680;
        MinHeight = 380;
        FlowDirection = StudioStrings.English ? FlowDirection.LeftToRight : FlowDirection.RightToLeft;
        UseLayoutRounding = true;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ThemeManager.AttachWindow(this);

        var byId = plan.AnalyzedClusters.ToDictionary(c => c.ClusterId, StringComparer.Ordinal);
        rows = plan.Recommendations
            .Where(r => byId.ContainsKey(r.ClusterId))
            .Select(r => new ScoutRow(r, byId[r.ClusterId]))
            .ToList();

        var layout = DialogLayout.Create(Title, StudioStrings.L("اختر المجموعات التي تريد تطبيق توصيات الكشّاف عليها.", "Select the groups whose recommendations you want to apply."));

        int totalFiles = plan.Recommendations.Where(r => byId.ContainsKey(r.ClusterId)).Sum(r => byId[r.ClusterId].FileCount);
        var summary = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
        var metrics = new List<(string, string)>
        {
            (StudioStrings.L("مجموعات هيكلية", "Structure groups"), rows.Count.ToString("N0")),
            (StudioStrings.L("ملفات", "Files"), totalFiles.ToString("N0"))
        };
        if (plan.Tokens.TotalTokens > 0) metrics.Add((StudioStrings.L("توكنات التحليل", "Analysis tokens"), plan.Tokens.TotalTokens.ToString("N0")));
        metrics.Add((StudioStrings.L("المزوّد والنموذج", "Provider and model"), $"{plan.Provider} / {plan.Model}"));
        DialogLayout.SetMetrics(summary, metrics.ToArray());
        DockPanel.SetDock(summary, Dock.Top);
        layout.Children.Add(summary);

        var buttons = DialogLayout.AddFooter(layout);
        var apply = new Button
        {
            Content = StudioStrings.L("تطبيق التوصيات المحددة", "Apply selected recommendations"),
            IsDefault = true,
            IsEnabled = rows.Count > 0
        };
        apply.SetResourceReference(StyleProperty, "PrimaryButtonStyle");
        apply.Click += (_, _) => DialogResult = true;
        buttons.Children.Add(apply);

        var selectAll = new Button { Content = StudioStrings.L("تحديد الكل", "Select all") };
        selectAll.Click += (_, _) => { foreach (var r in rows) r.Selected = true; };
        buttons.Children.Add(selectAll);

        var clearAll = new Button { Content = StudioStrings.L("إلغاء الكل", "Clear all") };
        clearAll.Click += (_, _) => { foreach (var r in rows) r.Selected = false; };
        buttons.Children.Add(clearAll);

        buttons.Children.Add(DialogLayout.CancelButton());

        var grid = new DataGrid
        {
            AutoGenerateColumns = false,
            CanUserAddRows = false,
            MinRowHeight = 40,
            FontSize = 12.5,
            ItemsSource = rows
        };

        grid.Columns.Add(new DataGridCheckBoxColumn
        {
            Header = StudioStrings.L("تطبيق", "Apply"),
            Binding = new Binding(nameof(ScoutRow.Selected)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
            Width = 58
        });

        var ltrStyle = DialogLayout.SourceCellStyle();
        ltrStyle.Setters.Add(new Setter(ToolTipProperty, new Binding("Text") { RelativeSource = RelativeSource.Self }));
        grid.Columns.Add(new DataGridTextColumn
        {
            Header = StudioStrings.L("المجموعة الهيكلية", "Structure group"),
            Binding = new Binding(nameof(ScoutRow.GroupSummary)),
            IsReadOnly = true,
            Width = new DataGridLength(1.4, DataGridLengthUnitType.Star),
            ElementStyle = ltrStyle
        });

        var actionStyle = new Style(typeof(TextBlock));
        actionStyle.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension("DangerFg")));
        foreach (var (action, color) in new[] { ("include_all", "SuccessFg"), ("include_fields", "InfoFg") })
        {
            var trigger = new DataTrigger { Binding = new Binding(nameof(ScoutRow.Action)), Value = action };
            trigger.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension(color)));
            actionStyle.Triggers.Add(trigger);
        }
        actionStyle.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.Medium));
        actionStyle.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));
        actionStyle.Setters.Add(new Setter(TextBlock.PaddingProperty, new Thickness(8, 0, 8, 0)));
        grid.Columns.Add(new DataGridTextColumn
        {
            Header = StudioStrings.L("التوصية", "Recommendation"),
            Binding = new Binding(nameof(ScoutRow.ActionLabel)),
            IsReadOnly = true,
            Width = DataGridLength.Auto,
            MinWidth = 144,
            ElementStyle = actionStyle
        });

        grid.Columns.Add(new DataGridTextColumn
        {
            Header = StudioStrings.L("الحقول المختارة", "Selected fields"),
            Binding = new Binding(nameof(ScoutRow.FieldsSummary)),
            IsReadOnly = true,
            Width = new DataGridLength(1.1, DataGridLengthUnitType.Star),
            ElementStyle = ltrStyle
        });

        grid.Columns.Add(new DataGridTextColumn
        {
            Header = StudioStrings.L("الثقة", "Confidence"),
            Binding = new Binding(nameof(ScoutRow.ConfidenceLabel)),
            IsReadOnly = true,
            Width = DataGridLength.Auto,
            MinWidth = 100
        });

        var reasonStyle = new Style(typeof(TextBlock));
        reasonStyle.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap));
        reasonStyle.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));
        reasonStyle.Setters.Add(new Setter(TextBlock.PaddingProperty, new Thickness(8, 0, 8, 0)));
        grid.Columns.Add(new DataGridTextColumn
        {
            Header = StudioStrings.L("السبب", "Reason"),
            Binding = new Binding(nameof(ScoutRow.Reason)),
            IsReadOnly = true,
            MinWidth = 160,
            Width = new DataGridLength(1.6, DataGridLengthUnitType.Star),
            ElementStyle = reasonStyle
        });

        layout.Children.Add(grid);
        Content = layout;
    }
}
