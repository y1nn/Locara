using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Locara.Core;

namespace Locara.Desktop;

internal sealed partial class ChatBridgeWindow : Window
{
    private sealed class PreviewRowView(ChatBridgeReplyItem item)
    {
        public string WireId => item.WireId;
        public string Source => item.Unit.Source;
        public string Target => item.Target;
        public int StateRank => ChatBridgeViewLogic.GetPreviewRowStateRank(item);
        public string StatusLabel => ChatBridgeViewLogic.FormatPreviewRowStatus(item, StudioStrings.English, StudioStrings.Diagnostic);
    }

    private readonly string projectPath;
    private readonly string engine;
    private readonly ChatBridgeSession session;

    private readonly RadioButton copyModeTab = new() { Content = StudioStrings.L("نسخ ولصق سريع (دفعة واحدة)", "Copy and paste one batch"), GroupName = "BridgeModes" };
    private readonly RadioButton agentPackTab = new() { Content = StudioStrings.L("حزمة ملفات للوكيل (آلاف السطور)", "Agent Pack for large projects"), GroupName = "BridgeModes" };
    private readonly ComboBox unitFilterBox = new() { Width = 248, SelectedValuePath = "Tag", VerticalAlignment = VerticalAlignment.Center };
    private readonly ComboBoxItem filterPendingItem = new() { Content = StudioStrings.L("النصوص المعلّقة فقط", "Pending only"), Tag = "pending" };
    private readonly ComboBoxItem filterDraftsItem = new() { Content = StudioStrings.L("المسودات للمراجعة / التحسين", "Drafts for review"), Tag = "drafts" };
    private readonly ComboBoxItem filterAllItem = new() { Content = StudioStrings.L("كل النصوص (إعادة ترجمة)", "All lines (retranslate)"), Tag = "all" };
    private readonly CheckBox autoApproveCheck = new() { Content = StudioStrings.L("اعتماد السطور السليمة تلقائياً", "Automatically approve valid lines"), VerticalAlignment = VerticalAlignment.Center };
    private readonly Button applyBtn = new() { Content = StudioStrings.L("حفظ وتجهيز الدفعة التالية ←", "Save and prepare next batch →"), IsEnabled = false };

    // Mode 1: Copy/Paste
    private readonly Grid copyPasteRoot = new();
    private readonly TextBlock summaryText = new() { FontSize = 12.5, FontWeight = FontWeights.Medium, TextWrapping = TextWrapping.Wrap };
    private readonly ComboBox batchSizeBox = new() { MinWidth = 235, SelectedValuePath = "Tag" };
    private readonly TextBox promptBox = new()
    {
        IsReadOnly = true,
        TextWrapping = TextWrapping.Wrap,
        AcceptsReturn = true,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Height = 130,
        FontSize = 11.5,
        FlowDirection = FlowDirection.RightToLeft,
        Padding = new Thickness(8, 6, 8, 6)
    };
    private readonly TextBlock copyStatusText = new() { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox replyBox = new()
    {
        TextWrapping = TextWrapping.Wrap,
        AcceptsReturn = true,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Height = 105,
        FontSize = 12,
        FlowDirection = FlowDirection.LeftToRight,
        Padding = new Thickness(8, 6, 8, 6)
    };
    private readonly TextBlock parseStatusText = new() { FontSize = 12, FontWeight = FontWeights.Medium, TextWrapping = TextWrapping.Wrap };
    private readonly DataGrid previewGrid = CreatePreviewGrid("#");
    private readonly Button copyBtn = new() { Content = StudioStrings.L("نسخ الطلب للحافظة", "Copy request") };
    private readonly Button refreshBtn = new() { Content = StudioStrings.L("تحديث الدفعة", "Refresh batch") };
    private readonly Button pasteBtn = new() { Content = StudioStrings.L("لصق من الحافظة", "Paste from clipboard") };
    private readonly Button parseBtn = new() { Content = StudioStrings.L("فحص ومعاينة الرد", "Check and preview reply") };
    private readonly Button clearBtn = new() { Content = StudioStrings.L("مسح", "Clear") };

    // Mode 2: Agent Pack
    private readonly Grid agentPackRoot = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock packSummaryText = new() { FontSize = 12.5, FontWeight = FontWeights.Medium, TextWrapping = TextWrapping.Wrap };
    private readonly ComboBox packBatchSizeBox = new() { MinWidth = 235, SelectedValuePath = "Tag" };
    private readonly Button exportPackBtn = new() { Content = StudioStrings.L("تصدير حزمة للوكيل…", "Export Agent Pack…") };
    private readonly Button copyAgentPromptBtn = new() { Content = StudioStrings.L("نسخ أمر جاهز للوكيل", "Copy agent instructions"), IsEnabled = false };
    private readonly Button openPackDirBtn = new() { Content = StudioStrings.L("فتح المجلد", "Open folder"), IsEnabled = false };
    private readonly TextBlock exportStatusText = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly Button pickImportDirBtn = new() { Content = StudioStrings.L("اختيار وفحص مجلد مترجم…", "Choose translated folder…") };
    private readonly Button recheckExportedBtn = new() { Content = StudioStrings.L("فحص المجلد المُصدَّر الآن", "Check exported folder"), Visibility = Visibility.Collapsed };
    private readonly TextBlock packImportStatusText = new() { FontSize = 12, FontWeight = FontWeights.Medium, TextWrapping = TextWrapping.Wrap };
    private readonly DataGrid packPreviewGrid = CreatePreviewGrid(StudioStrings.L("الدفعة", "Batch"), idWidth: 136);

    private ChatBridgeScopeCounts lastCounts = new(0, 0, 0, 0);
    private ChatBridgeBatch? currentBatch;
    private ChatBridgeParseResult? currentParse;
    private AgentPackImportPreview? currentPackPreview;
    private string? lastExportedPackDir;
    private bool updatingFilter;
    private bool isBusy;

    public int TotalSavedCount { get; private set; }
    public List<(string Source, string Target)> AllNewlyApprovedPairs { get; } = [];
    internal bool HadSkippedRows { get; private set; }

    internal ChatBridgeWindow(
        string projectPath,
        string engine,
        PreRunEstimateScope scope,
        IReadOnlyList<Unit>? explicitScope = null,
        ChatBridgeUnitFilter initialFilter = ChatBridgeUnitFilter.PendingOnly)
    {
        _ = scope;
        this.projectPath = projectPath;
        this.engine = engine;
        session = new ChatBridgeSession(explicitScope);

        Title = StudioStrings.L("جسر الاشتراكات (ChatGPT / Claude / Antigravity)", "Chat bridge (ChatGPT / Claude / Antigravity)");
        Width = 980;
        Height = 760;
        MinWidth = 740;
        MinHeight = 560;
        FlowDirection = StudioStrings.English ? FlowDirection.LeftToRight : FlowDirection.RightToLeft;
        UseLayoutRounding = true;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ThemeManager.AttachWindow(this);

        var layout = DialogLayout.Create(
            Title,
            StudioStrings.L("استخدم اشتراكك في ChatGPT أو Claude أو Antigravity بدون API: بنسخ ولصق دفعة واحدة أو تصدير آلاف السطور كحزمة ملفات للوكيل.", "Use your subscription without an API. Copy a single batch or export thousands of lines for an agent."));

        var footer = DialogLayout.AddFooter(layout);
        applyBtn.SetResourceReference(StyleProperty, "PrimaryButtonStyle");
        applyBtn.Margin = new Thickness(0, 0, 8, 0);
        applyBtn.Click += PrimaryActionClick;

        var closeBtn = new Button { Content = StudioStrings.L("إغلاق", "Close"), IsCancel = true };
        closeBtn.SetResourceReference(StyleProperty, "GhostButtonStyle");
        closeBtn.Margin = new Thickness(0, 0, 14, 0);

        footer.Children.Add(applyBtn);
        footer.Children.Add(closeBtn);
        footer.Children.Add(autoApproveCheck);

        // Mode switcher tray + Unit filter dropdown
        copyModeTab.SetResourceReference(StyleProperty, "SegmentedRadioStyle");
        agentPackTab.SetResourceReference(StyleProperty, "SegmentedRadioStyle");
        copyModeTab.Checked += (_, _) => SwitchMode(isAgentPack: false);
        agentPackTab.Checked += (_, _) => SwitchMode(isAgentPack: true);

        var modePanel = new WrapPanel();
        modePanel.Children.Add(copyModeTab);
        modePanel.Children.Add(agentPackTab);

        var modeTray = new Border
        {
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(4),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = modePanel
        };
        modeTray.SetResourceReference(Border.BackgroundProperty, "BgSubtle");

        unitFilterBox.Items.Add(filterPendingItem);
        unitFilterBox.Items.Add(filterDraftsItem);
        unitFilterBox.Items.Add(filterAllItem);
        unitFilterBox.SelectionChanged += async (_, _) =>
        {
            if (!updatingFilter && !isBusy) await LoadCurrentBatchAsync();
        };

        var filterWrap = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var filterLabel = new TextBlock
        {
            Text = StudioStrings.L("نطاق السطور:", "Line scope"),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        filterLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        filterWrap.Children.Add(filterLabel);
        filterWrap.Children.Add(unitFilterBox);

        var headerControlsGrid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        headerControlsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerControlsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(modeTray, 0);
        Grid.SetColumn(filterWrap, 1);
        headerControlsGrid.Children.Add(modeTray);
        headerControlsGrid.Children.Add(filterWrap);
        DockPanel.SetDock(headerControlsGrid, Dock.Top);
        layout.Children.Add(headerControlsGrid);

        BuildCopyPasteRoot();
        BuildAgentPackRoot();

        var container = new Grid();
        container.Children.Add(copyPasteRoot);
        container.Children.Add(agentPackRoot);
        layout.Children.Add(new ScrollViewer
        {
            Content = container,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
        Content = layout;

        replyBox.TextChanged += (_, _) =>
        {
            currentParse = null;
            previewGrid.ItemsSource = null;
            SyncPrimaryActionState();
        };
        Closing += (_, args) => { if (isBusy) args.Cancel = true; };
        Loaded += async (_, _) =>
        {
            await LoadCurrentBatchAsync(initialFilter);
            if (ChatBridgeViewLogic.ShouldDefaultToAgentPack(currentBatch?.TotalPendingInScope ?? 0))
                agentPackTab.IsChecked = true;
            else
                copyModeTab.IsChecked = true;
        };
    }

    private ChatBridgeUnitFilter SelectedUnitFilter =>
        ChatBridgeViewLogic.ParseUnitFilterTag(unitFilterBox.SelectedValue as string);

    private void RefreshScopeCountsAndLabels(ChatBridgeUnitFilter? preferredInitialFilter = null)
    {
        lastCounts = session.Counts;
        updatingFilter = true;
        try
        {
            var labels = ChatBridgeViewLogic.FormatFilterLabels(lastCounts, StudioStrings.English);
            filterPendingItem.Content = labels.Pending;
            filterDraftsItem.Content = labels.Drafts;
            filterAllItem.Content = labels.All;

            if (preferredInitialFilter is { } init)
                unitFilterBox.SelectedValue = ChatBridgeViewLogic.UnitFilterToTag(init);
        }
        finally { updatingFilter = false; }
    }

    private string DescribeZeroUnitsMessage() =>
        ChatBridgeViewLogic.DescribeZeroUnits(lastCounts, SelectedUnitFilter, TotalSavedCount, session.RemainingCount, StudioStrings.English);

    private static Border CreateSubtleTopBar(TextBlock summary, ComboBox sizeSelector)
    {
        var topBar = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 0, 0, 10)
        };
        topBar.SetResourceReference(Border.BackgroundProperty, "BgSubtle");
        topBar.SetResourceReference(Border.BorderBrushProperty, "BorderSubtle");
        var topGrid = new Grid();
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        summary.SetResourceReference(TextBlock.ForegroundProperty, "AccentIndicator");
        summary.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(summary, 0);
        Grid.SetColumn(sizeSelector, 1);
        sizeSelector.Margin = new Thickness(10, 0, 0, 0);
        topGrid.Children.Add(summary);
        topGrid.Children.Add(sizeSelector);
        topBar.Child = topGrid;
        return topBar;
    }

    private static DataGrid CreatePreviewGrid(string idHeader, double idWidth = 62)
    {
        var grid = new DataGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            CanUserAddRows = false,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            EnableRowVirtualization = true,
            EnableColumnVirtualization = true,
            MinHeight = 135,
            MaxHeight = 320,
            RowHeight = 34,
            FontSize = 12
        };
        VirtualizingPanel.SetVirtualizationMode(grid, VirtualizationMode.Recycling);
        VirtualizingPanel.SetScrollUnit(grid, ScrollUnit.Pixel);

        var idStyle = new Style(typeof(TextBlock));
        idStyle.Setters.Add(new Setter(FrameworkElement.FlowDirectionProperty, FlowDirection.LeftToRight));
        idStyle.Setters.Add(new Setter(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center));
        idStyle.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));

        var rtlCell = DialogUiHelpers.CreateTextCellStyle(arabic: true);

        var statusStyle = new Style(typeof(TextBlock));
        statusStyle.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.Medium));
        statusStyle.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));
        statusStyle.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        statusStyle.Setters.Add(new Setter(TextBlock.PaddingProperty, new Thickness(8, 0, 8, 0)));
        statusStyle.Triggers.Add(DialogUiHelpers.CreateColorTrigger(nameof(PreviewRowView.StateRank), 0, "SuccessFg"));
        statusStyle.Triggers.Add(DialogUiHelpers.CreateColorTrigger(nameof(PreviewRowView.StateRank), 1, "WarningFg"));
        statusStyle.Triggers.Add(DialogUiHelpers.CreateColorTrigger(nameof(PreviewRowView.StateRank), 2, "DangerFg"));

        grid.Columns.Add(new DataGridTextColumn { Header = idHeader, Binding = new Binding(nameof(PreviewRowView.WireId)), Width = idWidth, ElementStyle = idStyle });
        grid.Columns.Add(new DataGridTextColumn { Header = StudioStrings.L("الأصل", "Original"), Binding = new Binding(nameof(PreviewRowView.Source)), Width = new DataGridLength(1.1, DataGridLengthUnitType.Star), ElementStyle = DialogLayout.SourceCellStyle() });
        grid.Columns.Add(new DataGridTextColumn { Header = StudioStrings.L("الترجمة العربية", "Arabic translation"), Binding = new Binding(nameof(PreviewRowView.Target)), Width = new DataGridLength(1.2, DataGridLengthUnitType.Star), ElementStyle = rtlCell });
        grid.Columns.Add(new DataGridTextColumn { Header = StudioStrings.L("الفحص", "Check"), Binding = new Binding(nameof(PreviewRowView.StatusLabel)), Width = new DataGridLength(0.95, DataGridLengthUnitType.Star), ElementStyle = statusStyle });
        return grid;
    }

    private bool IsAgentPackMode => agentPackTab.IsChecked == true;

    private void SwitchMode(bool isAgentPack)
    {
        copyPasteRoot.Visibility = isAgentPack ? Visibility.Collapsed : Visibility.Visible;
        agentPackRoot.Visibility = isAgentPack ? Visibility.Visible : Visibility.Collapsed;
        applyBtn.Content = isAgentPack ? StudioStrings.L("استيراد وحفظ الترجمات السليمة", "Import and save valid translations") : StudioStrings.L("حفظ وتجهيز الدفعة التالية ←", "Save and prepare next batch →");
        SyncPrimaryActionState();
    }

    private void SyncPrimaryActionState()
    {
        if (isBusy)
        {
            applyBtn.IsEnabled = false;
            return;
        }

        if (IsAgentPackMode)
        {
            applyBtn.IsEnabled = currentPackPreview?.CanApply == true;
        }
        else
        {
            int saveable = currentParse?.IsValid == true
                ? currentParse.Items.Count(i => !i.HasTokenError)
                : 0;
            applyBtn.IsEnabled = saveable > 0;
        }
    }

    private async void PrimaryActionClick(object sender, RoutedEventArgs e)
    {
        if (isBusy) return;
        if (IsAgentPackMode)
            await ApplyAgentPackAsync();
        else
            await ApplyCopyPasteAndAdvanceAsync();
    }

    private bool ConfirmApprovedChanges(IReadOnlyList<ChatBridgeReplyItem> items)
    {
        string? warning = ChatBridgeViewLogic.BuildApprovedChangesWarning(items, autoApproveCheck.IsChecked == true, StudioStrings.English);
        if (warning == null) return true;
        return MessageBox.Show(this, warning,
            "Locara", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    private void SetBusy(bool busy)
    {
        isBusy = busy;
        unitFilterBox.IsEnabled = copyModeTab.IsEnabled = agentPackTab.IsEnabled = !busy;
        copyPasteRoot.IsEnabled = agentPackRoot.IsEnabled = autoApproveCheck.IsEnabled = !busy;
        pickImportDirBtn.IsEnabled = !busy;
        recheckExportedBtn.IsEnabled = !busy;
        RefreshAgentPackSummary();
        SyncPrimaryActionState();
    }
}
