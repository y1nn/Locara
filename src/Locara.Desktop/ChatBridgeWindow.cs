using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Locara.Core;
using Microsoft.Win32;

namespace Locara.Desktop;

internal sealed class ChatBridgeWindow : Window
{
    private sealed class PreviewRowView(ChatBridgeReplyItem item)
    {
        public string WireId => item.WireId;
        public string Source => item.Unit.Source;
        public string Target => item.Target;
        public int StateRank => item.HasTokenError ? 2 : item.HasAnyWarning ? 1 : 0;
        public string StatusLabel
        {
            get
            {
                if (item.HasTokenError) return StudioStrings.L("خطأ رموز: ", "Placeholder error · ") + StudioStrings.Diagnostic(item.TokenWarning);
                var parts = new List<string>();
                if (item.GlossaryWarning.Length > 0) parts.Add(StudioStrings.Diagnostic(item.GlossaryWarning));
                if (item.LengthWarning.Length > 0) parts.Add(StudioStrings.Diagnostic(item.LengthWarning));
                return parts.Count == 0 ? StudioStrings.L("جاهز ✓", "Ready ✓") : string.Join(" · ", parts);
            }
        }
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
            if ((currentBatch?.TotalPendingInScope ?? 0) > 250)
                agentPackTab.IsChecked = true;
            else
                copyModeTab.IsChecked = true;
        };
    }

    private ChatBridgeUnitFilter SelectedUnitFilter => (unitFilterBox.SelectedValue as string) switch
    {
        "drafts" => ChatBridgeUnitFilter.DraftsForReview,
        "all" => ChatBridgeUnitFilter.AllUnits,
        _ => ChatBridgeUnitFilter.PendingOnly
    };

    private void RefreshScopeCountsAndLabels(ChatBridgeUnitFilter? preferredInitialFilter = null)
    {
        lastCounts = session.Counts;
        updatingFilter = true;
        try
        {
            filterPendingItem.Content = (StudioStrings.English ? $"Pending only ({lastCounts.Pending:N0})" : $"النصوص المعلّقة فقط ({lastCounts.Pending:N0})");
            filterDraftsItem.Content = (StudioStrings.English ? $"Drafts for review ({lastCounts.Drafts:N0})" : $"المسودات للمراجعة ({lastCounts.Drafts:N0})");
            filterAllItem.Content = (StudioStrings.English ? $"All lines · retranslate ({lastCounts.Total:N0})" : $"كل النصوص — إعادة ترجمة ({lastCounts.Total:N0})");

            if (preferredInitialFilter is { } init)
            {
                unitFilterBox.SelectedValue = init switch
                {
                    ChatBridgeUnitFilter.DraftsForReview => "drafts",
                    ChatBridgeUnitFilter.AllUnits => "all",
                    _ => "pending"
                };
            }
        }
        finally { updatingFilter = false; }
    }

    private string DescribeZeroUnitsMessage()
    {
        if (TotalSavedCount > 0 && session.RemainingCount == 0)
            return StudioStrings.L("اكتملت معالجة النصوص المتاحة في هذا النطاق لهذه الجلسة.", "All available lines in this scope have been processed for this session.");
        if (lastCounts.Total == 0)
            return StudioStrings.L("لم يُعثر على نصوص في المشروع — افحص ملفات اللعبة أولاً من المرحلة 1 (المصدر والملفات).", "No lines found. Scan the project files first.");

        return SelectedUnitFilter switch
        {
            ChatBridgeUnitFilter.PendingOnly =>
                (StudioStrings.English ? $"No pending lines. There are {lastCounts.Drafts:N0} drafts and {lastCounts.Approved:N0} approved lines." : $"لا توجد نصوص معلّقة (0) — يوجد {lastCounts.Drafts:N0} مسودة و{lastCounts.Approved:N0} معتمد؛ اختر «المسودات» أو «كل النصوص» من «نطاق السطور» أعلاه."),
            ChatBridgeUnitFilter.DraftsForReview =>
                (StudioStrings.English ? $"No drafts to review. There are {lastCounts.Pending:N0} pending and {lastCounts.Approved:N0} approved lines." : $"لا توجد مسودات قيد المراجعة (0) — يوجد {lastCounts.Pending:N0} معلّق و{lastCounts.Approved:N0} معتمد."),
            _ => StudioStrings.L("لا توجد نصوص مطابقة للفلتر المختار حالياً.", "No lines match this filter.")
        };
    }

    private void BuildCopyPasteRoot()
    {
        copyPasteRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        copyPasteRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        copyPasteRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        copyPasteRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        batchSizeBox.Items.Add(new ComboBoxItem { Content = StudioStrings.L("20 نصاً / دفعة", "20 lines per batch"), Tag = "20" });
        batchSizeBox.Items.Add(new ComboBoxItem { Content = StudioStrings.L("40 نصاً / دفعة", "40 lines per batch"), Tag = "40" });
        batchSizeBox.Items.Add(new ComboBoxItem { Content = StudioStrings.L("60 نصاً / دفعة", "60 lines"), Tag = "60" });
        batchSizeBox.Items.Add(new ComboBoxItem { Content = StudioStrings.L("100 نص / دفعة", "100 lines per batch"), Tag = "100" });
        batchSizeBox.Items.Add(new ComboBoxItem { Content = StudioStrings.L("200 نص / دفعة", "200 lines per batch"), Tag = "200" });
        batchSizeBox.SelectedValue = "40";
        batchSizeBox.SelectionChanged += async (_, _) => await LoadCurrentBatchAsync();

        var topBar = CreateSubtleTopBar(summaryText, batchSizeBox);
        Grid.SetRow(topBar, 0);
        copyPasteRoot.Children.Add(topBar);

        promptBox.SetResourceReference(TextBox.FontFamilyProperty, "MonoFont");
        copyBtn.SetResourceReference(StyleProperty, "PrimaryButtonStyle");
        copyBtn.Padding = new Thickness(12, 5, 12, 5);
        copyBtn.Margin = new Thickness(0, 0, 6, 0);
        copyBtn.Click += CopyPromptClick;
        refreshBtn.SetResourceReference(StyleProperty, "GhostButtonStyle");
        refreshBtn.Padding = new Thickness(10, 5, 10, 5);
        refreshBtn.Margin = new Thickness(0, 0, 10, 0);
        refreshBtn.Click += async (_, _) => await LoadCurrentBatchAsync(refresh: true);
        copyStatusText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");

        var step1Header = new WrapPanel { Margin = new Thickness(0, 0, 0, 6), VerticalAlignment = VerticalAlignment.Center };
        step1Header.Children.Add(new TextBlock { Text = StudioStrings.L("1. الطلب الجاهز للنسخ:", "1. Copy the request"), FontSize = 12.5, FontWeight = FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
        step1Header.Children.Add(copyBtn);
        step1Header.Children.Add(refreshBtn);
        step1Header.Children.Add(copyStatusText);

        var step1Panel = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        step1Panel.Children.Add(step1Header);
        step1Panel.Children.Add(promptBox);
        Grid.SetRow(step1Panel, 1);
        copyPasteRoot.Children.Add(step1Panel);

        replyBox.SetResourceReference(TextBox.FontFamilyProperty, "MonoFont");
        pasteBtn.Padding = new Thickness(11, 5, 11, 5);
        pasteBtn.Margin = new Thickness(0, 0, 6, 0);
        pasteBtn.Click += PasteReplyClick;
        parseBtn.Padding = new Thickness(11, 5, 11, 5);
        parseBtn.Margin = new Thickness(0, 0, 6, 0);
        parseBtn.Click += async (_, _) => await ParseCurrentReplyAsync();
        clearBtn.SetResourceReference(StyleProperty, "GhostButtonStyle");
        clearBtn.Padding = new Thickness(9, 5, 9, 5);
        clearBtn.Margin = new Thickness(0);
        clearBtn.Click += (_, _) =>
        {
            replyBox.Clear();
            currentParse = null;
            previewGrid.ItemsSource = null;
            SyncPrimaryActionState();
            parseStatusText.Text = StudioStrings.L("الصق ردّ JSON من ChatGPT أو Claude أو Antigravity ثم افحصه.", "Paste the JSON reply from ChatGPT, Claude or Antigravity and check it.");
            parseStatusText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        };

        var step2Header = new WrapPanel { Margin = new Thickness(0, 0, 0, 6), VerticalAlignment = VerticalAlignment.Center };
        step2Header.Children.Add(new TextBlock { Text = StudioStrings.L("2. الصق ردّ النموذج (JSON):", "2. Paste the model reply (JSON)"), FontSize = 12.5, FontWeight = FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
        step2Header.Children.Add(pasteBtn);
        step2Header.Children.Add(parseBtn);
        step2Header.Children.Add(clearBtn);

        var step2Panel = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        step2Panel.Children.Add(step2Header);
        step2Panel.Children.Add(replyBox);
        Grid.SetRow(step2Panel, 2);
        copyPasteRoot.Children.Add(step2Panel);

        var step3Grid = new Grid();
        step3Grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        step3Grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        parseStatusText.Margin = new Thickness(0, 0, 0, 6);
        Grid.SetRow(parseStatusText, 0);
        step3Grid.Children.Add(parseStatusText);
        Grid.SetRow(previewGrid, 1);
        step3Grid.Children.Add(previewGrid);
        Grid.SetRow(step3Grid, 3);
        copyPasteRoot.Children.Add(step3Grid);
    }

    private void BuildAgentPackRoot()
    {
        agentPackRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        agentPackRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        agentPackRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        packBatchSizeBox.Items.Add(new ComboBoxItem { Content = StudioStrings.L("100 نص / ملف", "100 lines per file"), Tag = "100" });
        packBatchSizeBox.Items.Add(new ComboBoxItem { Content = StudioStrings.L("150 نصاً / ملف (موصى)", "150 lines per file (recommended)"), Tag = "150" });
        packBatchSizeBox.Items.Add(new ComboBoxItem { Content = StudioStrings.L("200 نص / ملف", "200 lines per file"), Tag = "200" });
        packBatchSizeBox.Items.Add(new ComboBoxItem { Content = StudioStrings.L("300 نص / ملف", "300 lines per file"), Tag = "300" });
        packBatchSizeBox.SelectedValue = "150";
        packBatchSizeBox.SelectionChanged += (_, _) => RefreshAgentPackSummary();

        var topBar = CreateSubtleTopBar(packSummaryText, packBatchSizeBox);
        Grid.SetRow(topBar, 0);
        agentPackRoot.Children.Add(topBar);

        // Step 1 Card: Export Agent Pack
        exportPackBtn.SetResourceReference(StyleProperty, "PrimaryButtonStyle");
        exportPackBtn.Padding = new Thickness(12, 6, 12, 6);
        exportPackBtn.Margin = new Thickness(0, 0, 6, 0);
        exportPackBtn.Click += ExportAgentPackClick;

        copyAgentPromptBtn.Padding = new Thickness(11, 6, 11, 6);
        copyAgentPromptBtn.Margin = new Thickness(0, 0, 6, 0);
        copyAgentPromptBtn.Click += CopyAgentPromptClick;

        openPackDirBtn.SetResourceReference(StyleProperty, "GhostButtonStyle");
        openPackDirBtn.Padding = new Thickness(10, 6, 10, 6);
        openPackDirBtn.Margin = new Thickness(0);
        openPackDirBtn.Click += OpenExportedPackDirClick;

        var exportActions = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        exportActions.Children.Add(exportPackBtn);
        exportActions.Children.Add(copyAgentPromptBtn);
        exportActions.Children.Add(openPackDirBtn);

        exportStatusText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        exportStatusText.Text = StudioStrings.L("تحتوي الحزمة على تعليمات للترجمة بالتسلسل وفاحص اختياري قبل الاستيراد. شغّل python -I validate.py في مجلد الحزمة التي صدّرتها.", "Includes sequential instructions and an optional check. Run python -I validate.py in your exported folder before import.");

        var exportStack = new StackPanel();
        exportStack.Children.Add(new TextBlock { Text = StudioStrings.L("1. تصدير حزمة ملفات للوكيل (Antigravity / Claude Code / Codex / ChatGPT Files)", "1. Export an Agent Pack (Antigravity, Claude Code or Codex)"), TextWrapping = TextWrapping.Wrap, FontSize = 13, FontWeight = FontWeights.Medium });
        exportStack.Children.Add(exportActions);
        exportStack.Children.Add(exportStatusText);

        var exportCard = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(14, 10, 14, 10),
            Margin = new Thickness(0, 0, 0, 10),
            Child = exportStack
        };
        exportCard.SetResourceReference(Border.BackgroundProperty, "BgSubtle");
        exportCard.SetResourceReference(Border.BorderBrushProperty, "BorderSubtle");
        Grid.SetRow(exportCard, 1);
        agentPackRoot.Children.Add(exportCard);

        // Step 2: Import & Preview Translated Folder
        var importGrid = new Grid();
        importGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        importGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        importGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        pickImportDirBtn.Padding = new Thickness(12, 6, 12, 6);
        pickImportDirBtn.Margin = new Thickness(0, 0, 6, 0);
        pickImportDirBtn.Click += PickAndPreviewPackClick;

        recheckExportedBtn.Padding = new Thickness(12, 6, 12, 6);
        recheckExportedBtn.Margin = new Thickness(0);
        recheckExportedBtn.Click += RecheckExportedPackClick;

        var importHeader = new WrapPanel { Margin = new Thickness(0, 0, 0, 6), VerticalAlignment = VerticalAlignment.Center };
        importHeader.Children.Add(new TextBlock { Text = StudioStrings.L("2. استيراد المجلد بعد انتهاء الوكيل (يدعم الاستيراد الجزئي والتراكمي):", "2. Import agent results (partial and incremental imports supported)"), TextWrapping = TextWrapping.Wrap, FontSize = 13, FontWeight = FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
        importHeader.Children.Add(pickImportDirBtn);
        importHeader.Children.Add(recheckExportedBtn);
        Grid.SetRow(importHeader, 0);
        importGrid.Children.Add(importHeader);

        packImportStatusText.Text = StudioStrings.L("بعد أن يملأ الوكيل مجلد translated/، اضغط «اختيار وفحص مجلد مترجم…» لمعاينة النتائج وحفظها.", "After the agent fills translated/, choose the translated folder to preview and save results.");
        packImportStatusText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        packImportStatusText.Margin = new Thickness(0, 0, 0, 6);
        Grid.SetRow(packImportStatusText, 1);
        importGrid.Children.Add(packImportStatusText);

        Grid.SetRow(packPreviewGrid, 2);
        importGrid.Children.Add(packPreviewGrid);

        Grid.SetRow(importGrid, 2);
        agentPackRoot.Children.Add(importGrid);
    }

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

        var rtlCell = new Style(typeof(TextBlock));
        rtlCell.Setters.Add(new Setter(FrameworkElement.FlowDirectionProperty, FlowDirection.RightToLeft));
        rtlCell.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));
        rtlCell.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        rtlCell.Setters.Add(new Setter(TextBlock.PaddingProperty, new Thickness(8, 0, 8, 0)));

        var statusStyle = new Style(typeof(TextBlock));
        statusStyle.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.Medium));
        statusStyle.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));
        statusStyle.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        statusStyle.Setters.Add(new Setter(TextBlock.PaddingProperty, new Thickness(8, 0, 8, 0)));
        statusStyle.Triggers.Add(CreateColorTrigger(nameof(PreviewRowView.StateRank), 0, "SuccessFg"));
        statusStyle.Triggers.Add(CreateColorTrigger(nameof(PreviewRowView.StateRank), 1, "WarningFg"));
        statusStyle.Triggers.Add(CreateColorTrigger(nameof(PreviewRowView.StateRank), 2, "DangerFg"));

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

    private int SelectedBatchSize =>
        int.TryParse(batchSizeBox.SelectedValue as string, out int n) ? Math.Clamp(n, 1, 200) : 40;

    private int SelectedPackBatchSize =>
        int.TryParse(packBatchSizeBox.SelectedValue as string, out int n) ? Math.Clamp(n, 20, 500) : 150;

    private async Task LoadCurrentBatchAsync(ChatBridgeUnitFilter? initialFilter = null, bool refresh = false)
    {
        SetBusy(true);
        var size = SelectedBatchSize;
        var filter = initialFilter ?? SelectedUnitFilter;
        Task<ChatBridgeBatch> LoadAsync(ChatBridgeUnitFilter requested) => Task.Run(() =>
        {
            using var store = new ProjectStore(projectPath);
            return session.Next(store, requested, size, refresh);
        });
        currentBatch = null;
        currentParse = null;
        promptBox.Clear();
        try
        {
            currentBatch = await LoadAsync(filter);
            RefreshScopeCountsAndLabels(initialFilter);
            if (SelectedUnitFilter != filter) currentBatch = await LoadAsync(SelectedUnitFilter);
            previewGrid.ItemsSource = null;
            replyBox.Clear();
            copyStatusText.Text = "";
            SyncPrimaryActionState();

            if (currentBatch.Entries.Count == 0)
            {
                promptBox.Text = "";
                copyBtn.IsEnabled = false;
                pasteBtn.IsEnabled = false;
                parseBtn.IsEnabled = false;
                string emptyMsg = DescribeZeroUnitsMessage();
                summaryText.Text = emptyMsg;
                parseStatusText.Text = TotalSavedCount > 0
                    ? (StudioStrings.English ? $"Saved {TotalSavedCount:N0} translations this session." : $"تم حفظ {TotalSavedCount:N0} ترجمة في هذه الجلسة.")
                    : emptyMsg;
                parseStatusText.SetResourceReference(TextBlock.ForegroundProperty, lastCounts.Total == 0 ? "WarningFg" : "TextSecondary");
                return;
            }

            copyBtn.IsEnabled = true;
            pasteBtn.IsEnabled = true;
            parseBtn.IsEnabled = true;
            promptBox.Text = currentBatch.PromptText;
            summaryText.Text =
                (StudioStrings.English ? $"Scope · {currentBatch.TotalPendingInScope:N0} lines (~{currentBatch.EstimatedTotalBatches:N0} batches) · " : $"في النطاق المختار: {currentBatch.TotalPendingInScope:N0} نص (~{currentBatch.EstimatedTotalBatches:N0} دفعة) · ")
                + (StudioStrings.English ? $"This batch · {currentBatch.Entries.Count:N0} lines (~{currentBatch.EstimatedPromptTokens:N0} tokens) · " : $"الدفعة الحالية: {currentBatch.Entries.Count:N0} نص (~{currentBatch.EstimatedPromptTokens:N0} توكن) · ")
                + (StudioStrings.English ? $"Section · {currentBatch.Section} · Saved {TotalSavedCount:N0}" : $"القسم: {currentBatch.Section} · المحفوظ: {TotalSavedCount:N0}");
            parseStatusText.Text = StudioStrings.L("انسخ الطلب من الخطوة 1، الصقه في اشتراكك (ChatGPT / Claude / Antigravity)، ثم الصق ردّ JSON هنا.", "Copy the request above into your chat, then paste the JSON reply here.");
            parseStatusText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        }
        catch (Exception error)
        {
            HadSkippedRows = true;
            parseStatusText.Text = StudioStrings.Error(error);
            parseStatusText.SetResourceReference(TextBlock.ForegroundProperty, "DangerFg");
        }
        finally { SetBusy(false); }
    }

    private void RefreshAgentPackSummary()
    {
        int matchingCount = currentBatch == null ? 0 : session.RemainingCount;
        int packSize = SelectedPackBatchSize;
        int files = matchingCount == 0 ? 0 : (int)Math.Ceiling((double)matchingCount / packSize);
        packSummaryText.Text = matchingCount == 0
            ? DescribeZeroUnitsMessage()
            : (StudioStrings.English ? $"Ready to export {matchingCount:N0} lines ({files:N0} files × {packSize} lines) · Saved this session {TotalSavedCount:N0}" : $"جاهز للتصدير: {matchingCount:N0} نص ({files:N0} ملف دفعة × {packSize} نص) · المحفوظ في الجلسة: {TotalSavedCount:N0}");
        exportPackBtn.IsEnabled = matchingCount > 0 && !isBusy;
    }

    private void CopyPromptClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(promptBox.Text)) return;
        try
        {
            Clipboard.SetText(promptBox.Text);
            copyStatusText.SetResourceReference(TextBlock.ForegroundProperty, "SuccessFg");
            copyStatusText.Text = StudioStrings.L("تم النسخ ✓ — الصقه في محادثة اشتراكك", "Copied ✓ Paste into your chat.");
        }
        catch (ExternalException)
        {
            copyStatusText.SetResourceReference(TextBlock.ForegroundProperty, "WarningFg");
            copyStatusText.Text = StudioStrings.L("تعذّر فتح الحافظة — انسخ النص يدوياً (Ctrl+C).", "Clipboard unavailable. Copy manually with Ctrl+C.");
        }
    }

    private async void PasteReplyClick(object sender, RoutedEventArgs e)
    {
        try
        {
            string text = Clipboard.GetText();
            if (string.IsNullOrWhiteSpace(text))
            {
                parseStatusText.Text = StudioStrings.L("الحافظة فارغة.", "Clipboard is empty.");
                parseStatusText.SetResourceReference(TextBlock.ForegroundProperty, "WarningFg");
                return;
            }
            replyBox.Text = text;
            await ParseCurrentReplyAsync();
        }
        catch (ExternalException)
        {
            parseStatusText.Text = StudioStrings.L("تعذّر قراءة الحافظة — الصق الرد يدوياً (Ctrl+V).", "Cannot read clipboard. Paste manually with Ctrl+V.");
            parseStatusText.SetResourceReference(TextBlock.ForegroundProperty, "WarningFg");
        }
    }

    private async Task ParseCurrentReplyAsync()
    {
        if (currentBatch == null || currentBatch.Entries.Count == 0) return;
        var batch = currentBatch;
        string reply = replyBox.Text;
        SetBusy(true);
        currentParse = null;
        try
        {
            currentParse = await Task.Run(() =>
            {
                using var store = new ProjectStore(projectPath);
                return ChatBridge.ParseReply(batch, reply, engine, store.Glossary());
            });
            if (!currentParse.IsValid)
            {
                previewGrid.ItemsSource = null;
                SyncPrimaryActionState();
                parseStatusText.Text = currentParse.Error.Length > 0 ? StudioStrings.Diagnostic(currentParse.Error) : StudioStrings.L("لم يُعثر على ترجمات مطابقة في الرد.", "No matching translations found in the reply.");
                parseStatusText.SetResourceReference(TextBlock.ForegroundProperty, "DangerFg");
                return;
            }

            var rows = currentParse.Items.Select(i => new PreviewRowView(i)).ToList();
            previewGrid.ItemsSource = rows;

            int tokenErrors = currentParse.Items.Count(i => i.HasTokenError);
            int saveable = currentParse.Items.Count - tokenErrors;
            int warnings = currentParse.Items.Count(i => !i.HasTokenError && i.HasAnyWarning);
            SyncPrimaryActionState();

            var parts = new List<string> { (StudioStrings.English ? $"Ready to save {saveable:N0} of {currentBatch.Entries.Count:N0}" : $"جاهز للحفظ: {saveable:N0} من {currentBatch.Entries.Count:N0}") };
            if (currentParse.MissingWireIds.Count > 0)
                parts.Add((StudioStrings.English ? $"Missing {currentParse.MissingWireIds.Count:N0}" : $"مفقود: {currentParse.MissingWireIds.Count:N0}"));
            if (tokenErrors > 0)
                parts.Add((StudioStrings.English ? $"Placeholder errors to skip · {tokenErrors:N0}" : $"أخطاء رموز (ستُتخطّى): {tokenErrors:N0}"));
            if (warnings > 0)
                parts.Add((StudioStrings.English ? $"Glossary or length notes · {warnings:N0}" : $"ملاحظات معجم/طول: {warnings:N0}"));

            parseStatusText.Text = string.Join(" · ", parts);
            parseStatusText.SetResourceReference(
                TextBlock.ForegroundProperty,
                warnings > 0 || tokenErrors > 0 || currentParse.MissingWireIds.Count > 0 ? "WarningFg" : "SuccessFg");
        }
        catch (Exception error)
        {
            HadSkippedRows = true;
            SyncPrimaryActionState();
            parseStatusText.Text = StudioStrings.Error(error);
            parseStatusText.SetResourceReference(TextBlock.ForegroundProperty, "DangerFg");
        }
        finally { SetBusy(false); }
    }

    private async void ExportAgentPackClick(object sender, RoutedEventArgs e)
    {
        if (isBusy) return;
        var picker = new OpenFolderDialog { Title = StudioStrings.L("اختر مجلد تصدير حزمة الوكيل (Agent Pack)", "Choose where to export the Agent Pack") };
        if (picker.ShowDialog(this) != true) return;

        string chosenDir = picker.FolderName;
        int packSize = SelectedPackBatchSize;
        SetBusy(true);
        try
        {
            var result = await Task.Run(() =>
            {
                using var store = new ProjectStore(projectPath);
                string targetDir = Directory.EnumerateFileSystemEntries(chosenDir).Any()
                    ? Path.Combine(chosenDir, "Locara-AgentPack")
                    : chosenDir;
                if (Directory.Exists(targetDir) && Directory.EnumerateFileSystemEntries(targetDir).Any())
                    throw new InvalidOperationException(StudioStrings.L("اختر مجلداً فارغاً لحماية ملفات الحزمة السابقة.", "Choose an empty folder to protect earlier exports."));
                return session.ExportRemaining(store, targetDir, packSize);
            });

            lastExportedPackDir = result.OutputDirectory;
            copyAgentPromptBtn.IsEnabled = true;
            openPackDirBtn.IsEnabled = true;
            recheckExportedBtn.Visibility = Visibility.Visible;
            exportStatusText.Text =
                (StudioStrings.English ? $"Exported {result.TotalUnits:N0} lines in {result.BatchCount:N0} batch files to\n{result.OutputDirectory}" : $"تم التصدير ✓: {result.TotalUnits:N0} نص في {result.BatchCount:N0} ملف دفعة داخل:\n{result.OutputDirectory}");
            exportStatusText.SetResourceReference(TextBlock.ForegroundProperty, "SuccessFg");
        }
        catch (Exception error)
        {
            HadSkippedRows = true;
            exportStatusText.Text = StudioStrings.Error(error);
            exportStatusText.SetResourceReference(TextBlock.ForegroundProperty, "DangerFg");
        }
        finally
        {
            SetBusy(false);
            RefreshAgentPackSummary();
        }
    }

    private void CopyAgentPromptClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(lastExportedPackDir)) return;
        string prompt =
            (StudioStrings.English ? $"Read `{Path.Combine(lastExportedPackDir, "INSTRUCTIONS.md")}` and follow all rules in it. Translate all batches in `batches/` into Arabic. Write flat JSON replies with matching filenames in `translated/`. Preserve every `id` exactly as supplied without renumbering. Skip files already complete in `translated/`." : $"اقرأ ملف التعليمات `{Path.Combine(lastExportedPackDir, "INSTRUCTIONS.md")}` ثم عرّب جميع ملفات الدفعات داخل `batches/` واكتب النتائج في `translated/` بنفس الأسماء بصيغة JSON مسطّحة مع الحفاظ حرفياً على كل قيمة `id` كما وردت في ملف الدفعة (دون إعادة ترقيم) حسب القواعد الصارمة المذكورة في الملف. تخطَّ أي ملف موجود ومكتمل مسبقاً في `translated/`.");
        try
        {
            Clipboard.SetText(prompt);
            exportStatusText.Text = (StudioStrings.English ? $"Instructions copied. Paste into Antigravity, Claude Code or Codex to process\n{lastExportedPackDir}" : $"نُسخ أمر التشغيل للوكيل ✓ — الصقه في Antigravity أو Claude Code أو Codex ليبدأ بمعالجة المجلد:\n{lastExportedPackDir}");
            exportStatusText.SetResourceReference(TextBlock.ForegroundProperty, "SuccessFg");
        }
        catch (ExternalException)
        {
            exportStatusText.Text = (StudioStrings.English ? $"Clipboard unavailable. Ask your agent to read INSTRUCTIONS.md in {lastExportedPackDir}" : $"تعذّر فتح الحافظة — وجّه الوكيل لقراءة INSTRUCTIONS.md داخل: {lastExportedPackDir}");
            exportStatusText.SetResourceReference(TextBlock.ForegroundProperty, "WarningFg");
        }
    }

    private void OpenExportedPackDirClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!Directory.Exists(lastExportedPackDir)) throw new DirectoryNotFoundException();
            Process.Start(new ProcessStartInfo(lastExportedPackDir) { UseShellExecute = true });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            exportStatusText.Text = StudioStrings.L("تعذّر فتح مجلد الحزمة. تحقّق من مساره.", "Cannot open the pack folder. Check its location.");
            exportStatusText.SetResourceReference(TextBlock.ForegroundProperty, "WarningFg");
        }
    }

    private async void PickAndPreviewPackClick(object sender, RoutedEventArgs e)
    {
        if (isBusy) return;
        var picker = new OpenFolderDialog { Title = StudioStrings.L("اختر مجلد حزمة الوكيل المترجم (يحتوي manifest.json و translated/)", "Choose the Agent Pack folder containing manifest.json and translated/") };
        if (!string.IsNullOrWhiteSpace(lastExportedPackDir) && Directory.Exists(lastExportedPackDir))
            picker.InitialDirectory = lastExportedPackDir;
        if (picker.ShowDialog(this) != true) return;
        await PreviewAgentPackFolderAsync(picker.FolderName);
    }

    private async void RecheckExportedPackClick(object sender, RoutedEventArgs e)
    {
        if (isBusy || string.IsNullOrWhiteSpace(lastExportedPackDir)) return;
        await PreviewAgentPackFolderAsync(lastExportedPackDir);
    }

    private async Task PreviewAgentPackFolderAsync(string folderPath)
    {
        SetBusy(true);
        try
        {
            var (preview, rows) = await Task.Run(() =>
            {
                using var store = new ProjectStore(projectPath);
                var data = ChatBridge.PreviewAgentPackImport(store, folderPath);
                return (data, data.Items.Select(i => new PreviewRowView(i)).ToList());
            });

            currentPackPreview = preview;
            lastExportedPackDir = preview.PackDirectory;
            openPackDirBtn.IsEnabled = true;
            copyAgentPromptBtn.IsEnabled = true;
            recheckExportedBtn.Visibility = Visibility.Visible;

            packPreviewGrid.ItemsSource = rows;

            var parts = new List<string>
            {
                (StudioStrings.English ? $"Translated batches · {preview.TranslatedBatchesFound:N0}/{preview.TotalBatchesInPack:N0}" : $"الدفعات المترجمة: {preview.TranslatedBatchesFound:N0}/{preview.TotalBatchesInPack:N0}"),
                (StudioStrings.English ? $"Ready to save · {preview.ReadyCount:N0}" : $"جاهز للحفظ: {preview.ReadyCount:N0}")
            };
            if (preview.MissingEntryCount > 0)
                parts.Add((StudioStrings.English ? $"Missing lines in replies · {preview.MissingEntryCount:N0} (" : $"أسطر مفقودة داخل ملفات الرد: {preview.MissingEntryCount:N0} (") +
                    string.Join(StudioStrings.L("، ", ", "), preview.MissingEntriesByBatch.Take(5).Select(x => (StudioStrings.English ? $"Batch {x.Key} · {x.Value}" : $"دفعة {x.Key}: {x.Value}"))) + ")");
            if (preview.TokenErrorCount > 0) parts.Add((StudioStrings.English ? $"Placeholder errors to skip · {preview.TokenErrorCount:N0}" : $"أخطاء رموز (ستُتخطّى): {preview.TokenErrorCount:N0}"));
            if (preview.StaleOrAlreadyTranslatedCount > 0) parts.Add((StudioStrings.English ? $"Already completed or changed · {preview.StaleOrAlreadyTranslatedCount:N0}" : $"مُنجَز/متغيّر مسبقاً: {preview.StaleOrAlreadyTranslatedCount:N0}"));
            if (preview.GlossaryWarningCount > 0) parts.Add((StudioStrings.English ? $"Glossary notes · {preview.GlossaryWarningCount:N0}" : $"ملاحظات معجم: {preview.GlossaryWarningCount:N0}"));
            if (preview.LengthWarningCount > 0) parts.Add((StudioStrings.English ? $"Too long · {preview.LengthWarningCount:N0}" : $"طول زائد: {preview.LengthWarningCount:N0}"));
            if (preview.ParseErrors.Count > 0) parts.Add((StudioStrings.English ? $"JSON read errors · {preview.ParseErrors.Count:N0}" : $"أخطاء قراءة JSON: {preview.ParseErrors.Count:N0}"));

            packImportStatusText.Text = string.Join(" · ", parts)
                + (preview.ParseErrors.Count > 0 ? "\n" + string.Join("\n", preview.ParseErrors.Take(3).Select(StudioStrings.Diagnostic)) : "");
            packImportStatusText.SetResourceReference(
                TextBlock.ForegroundProperty,
                preview.ParseErrors.Count + preview.TokenErrorCount + preview.MissingEntryCount + preview.MissingBatchFiles
                    + preview.StaleOrAlreadyTranslatedCount + preview.GlossaryWarningCount + preview.LengthWarningCount > 0 ? "WarningFg"
                : preview.ReadyCount > 0 ? "SuccessFg" : "TextSecondary");
        }
        catch (Exception error)
        {
            HadSkippedRows = true;
            currentPackPreview = null;
            packPreviewGrid.ItemsSource = null;
            packImportStatusText.Text = StudioStrings.Error(error);
            packImportStatusText.SetResourceReference(TextBlock.ForegroundProperty, "DangerFg");
        }
        finally
        {
            SetBusy(false);
            SyncPrimaryActionState();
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
        int count = items.Count(i => !i.HasTokenError && i.Unit.Status == "approved");
        int direct = autoApproveCheck.IsChecked == true ? items.Count(i => !i.HasTokenError) : 0;
        var warnings = new List<string>();
        if (direct > 0)
            warnings.Add(StudioStrings.L($"اخترت الاعتماد التلقائي. قد يُعتمد {direct:N0} سطرًا مباشرة دون مراجعتك.",
                $"Automatic approval is on. Up to {direct:N0} lines may be approved without your review."));
        if (count > 0)
            warnings.Add(StudioStrings.L($"قد تستبدل هذه الدفعة {count:N0} سطرًا معتمدًا.",
                $"This batch may replace {count:N0} approved lines."));
        if (warnings.Count == 0) return true;
        warnings.Add(StudioStrings.L("هل تريد المتابعة؟", "Continue?"));
        return MessageBox.Show(this, string.Join("\n\n", warnings),
            "Locara", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    private async Task ApplyCopyPasteAndAdvanceAsync()
    {
        if (currentParse is not { IsValid: true } parsed) return;
        if (!ConfirmApprovedChanges(parsed.Items)) return;
        bool approve = autoApproveCheck.IsChecked == true;
        SetBusy(true);
        try
        {
            var applied = await Task.Run(() =>
            {
                using var store = new ProjectStore(projectPath);
                return session.Apply(store, parsed, approve);
            });
            if (applied.AppliedCount == 0)
            {
                HadSkippedRows = true;
                parseStatusText.Text = StudioStrings.L("لم تُحفظ أي ترجمة. حدّث الدفعة لمراجعة الأسطر المتغيّرة.", "Nothing saved. Refresh the batch to review changed lines.");
                parseStatusText.SetResourceReference(TextBlock.ForegroundProperty, "WarningFg");
                return;
            }

            TotalSavedCount += applied.AppliedCount;
            AllNewlyApprovedPairs.AddRange(applied.NewlyApprovedPairs);
            await LoadCurrentBatchAsync();
            if (currentBatch == null) return;
            bool partial = RunOutcome.HasImportWarnings(applied.AppliedCount, applied.SkippedStaleCount + applied.SkippedTokenErrorCount,
                parsed.MissingWireIds.Count, parsed.Items.Count(item => item.HasAnyWarning));
            HadSkippedRows |= partial;
            copyStatusText.SetResourceReference(TextBlock.ForegroundProperty, partial ? "WarningFg" : "SuccessFg");
            copyStatusText.Text = (StudioStrings.English ? $"Saved {applied.AppliedCount:N0} translations." : $"حُفظت {applied.AppliedCount:N0} ترجمة.")
                    + (currentBatch?.Entries.Count > 0 ? StudioStrings.L(" الدفعة التالية جاهزة للنسخ.", " Next batch ready to copy.") : "")
                    + (partial ? MainWindow.L(" راجع الأسطر المتخطاة.", " Check skipped lines.") : "")
                    + (applied.SkippedStaleCount > 0 ? (StudioStrings.English ? $" · Changed lines {applied.SkippedStaleCount:N0}" : $" · أسطر تغيّرت: {applied.SkippedStaleCount:N0}") : "");
        }
        catch (Exception error)
        {
            HadSkippedRows = true;
            parseStatusText.Text = StudioStrings.Error(error);
            parseStatusText.SetResourceReference(TextBlock.ForegroundProperty, "DangerFg");
        }
        finally { SetBusy(false); }
    }

    internal bool HadSkippedRows { get; private set; }

    private async Task ApplyAgentPackAsync()
    {
        if (currentPackPreview is not { CanApply: true } preview) return;
        if (!ConfirmApprovedChanges(preview.Items)) return;
        bool autoApprove = autoApproveCheck.IsChecked == true;
        SetBusy(true);
        try
        {
            var result = await Task.Run(() =>
            {
                using var store = new ProjectStore(projectPath);
                var saved = ChatBridge.ApplyAgentPack(store, preview, autoApprove, skipTokenErrors: true);
                session.RecordPackImport(preview.UnitFilter, saved);
                return saved;
            });

            TotalSavedCount += result.AppliedCount;
            if (result.NewlyApprovedPairs.Count > 0)
                AllNewlyApprovedPairs.AddRange(result.NewlyApprovedPairs);

            currentPackPreview = null;
            packPreviewGrid.ItemsSource = null;
            bool partial = RunOutcome.HasImportWarnings(result.AppliedCount,
                result.SkippedTokenErrorCount + result.SkippedStaleCount + preview.StaleOrAlreadyTranslatedCount,
                preview.MissingEntryCount + preview.MissingBatchFiles,
                preview.ParseErrors.Count + preview.GlossaryWarningCount + preview.LengthWarningCount);
            HadSkippedRows |= partial;
            packImportStatusText.Text =
                (StudioStrings.English ? $"Saved {result.AppliedCount:N0} translations to this project" : $"تم حفظ {result.AppliedCount:N0} ترجمة في المشروع")
                + (result.ApprovedCount > 0 ? (StudioStrings.English ? $" (approved {result.ApprovedCount:N0})" : $" (معتمد: {result.ApprovedCount:N0})") : "")
                + (result.SkippedTokenErrorCount > 0 ? (StudioStrings.English ? $" · Placeholder errors skipped {result.SkippedTokenErrorCount:N0}" : $" · تخطّي أخطاء رموز: {result.SkippedTokenErrorCount:N0}") : "")
                + (result.SkippedStaleCount > 0 ? (StudioStrings.English ? $" · Changed lines {result.SkippedStaleCount:N0}" : $" · أسطر تغيّرت: {result.SkippedStaleCount:N0}") : "")
                + (preview.MissingEntryCount > 0 ? (StudioStrings.English ? $" · Missing lines {preview.MissingEntryCount:N0}" : $" · أسطر مفقودة: {preview.MissingEntryCount:N0}") : "")
                + (preview.MissingBatchFiles > 0 ? (StudioStrings.English ? $" · {preview.MissingBatchFiles:N0} batch files still untranslated." : $" · متبقٍ {preview.MissingBatchFiles:N0} ملف دفعة غير مترجم بعد.") : "");
            packImportStatusText.SetResourceReference(TextBlock.ForegroundProperty, partial ? "WarningFg" : "SuccessFg");

            await LoadCurrentBatchAsync(refresh: true);
        }
        catch (Exception error)
        {
            HadSkippedRows = true;
            packImportStatusText.Text = StudioStrings.Error(error);
            packImportStatusText.SetResourceReference(TextBlock.ForegroundProperty, "DangerFg");
        }
        finally
        {
            SetBusy(false);
            SyncPrimaryActionState();
        }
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

    private static DataTrigger CreateColorTrigger(string propertyName, object matchValue, string resourceKey)
    {
        var trigger = new DataTrigger
        {
            Binding = new Binding(propertyName),
            Value = matchValue
        };
        trigger.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension(resourceKey)));
        return trigger;
    }
}
