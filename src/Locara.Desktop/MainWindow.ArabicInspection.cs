using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Locara.Core;

namespace Locara.Desktop;

public partial class MainWindow
{
    private async void ShowArabicInspection(Action? opened = null)
    {
        if (projectPath is not { } path || work != null || openingProject || preparingTeam || updatingFiles) return;
        string? selected = (Rows.SelectedItem as Unit)?.Id;
        ArabicInspectionProject? session = null;
        await Run(async token =>
        {
            session = await Task.Run(() =>
            {
                using var project = ProjectStore.OpenReadOnly(path);
                return ArabicInspectionProject.Open(project);
            }, token);
        });
        if (session == null || !IsLoaded || projectPath != path || work != null) return;
        if (!session.CanInspect)
        {
            Notify(L("افحص المصدر الحالي أولًا لفتح معاينة العربية.", "Scan the current source to open Arabic preview."),
                NoticeKind.Warning);
            return;
        }

        var dialog = new ArabicInspectionWindow(path, session, selected, activePreviewFontFamily, livePreviewBoxWidth, livePreviewMode)
        {
            Owner = this
        };
        if (opened != null) dialog.ContentRendered += (_, _) => opened();
        dialog.ShowDialog();
        if (!dialog.ChangedProject || !IsLoaded || projectPath != path) return;
        InvalidateEditorCategoryCache();
        await RefreshRows(rememberView: true);
        if (!IsLoaded || projectPath != path) return;
        UpdateOverview();
        RefreshQaGate();
        SchedulePreRunCostEstimate();
    }
}

internal sealed partial class ArabicInspectionWindow : Window
{
    private readonly string path;
    private readonly ArabicInspectionProject session;
    private readonly string? initialId;
    private readonly TextBox search = new() { MinWidth = 100, MaxLength = 200, Margin = new(0, 0, 4, 0) };
    private readonly ListBox rows = new();
    private readonly ListBox history = new();
    private readonly ComboBox width = new() { Width = 70, ItemsSource = ArabicPreviewFormatter.SupportedBoxWidths };
    private readonly ComboBox mode = new() { MinWidth = 110 };
    private readonly ComboBox fonts = new() { MinWidth = 110 };
    private readonly TextBlock page = MessageText();
    private readonly TextBlock details = MessageText();
    private readonly TextBlock diagnostics = MessageText();
    private readonly TextBlock feedback = MessageText();
    private readonly TextBlock historyDetails = MessageText();
    private readonly TextBox original = ReadBox();
    private readonly TextBox translation = ReadBox();
    private readonly TextBox preview = ReadBox();
    private readonly TextBox proposal = ReadBox();
    private readonly TextBox before = ReadBox();
    private readonly TextBox after = ReadBox();
    private readonly Button apply = new();
    private readonly Button undo = new();
    private readonly Button previous = new();
    private readonly Button next = new();
    private int offset;
    private bool hasNext;
    private string query = "";
    private bool busy;
    private bool writing;
    private bool ready;
    private bool closed;
    private int historySelection;
    private ArabicRepairProposal? suggested;
    private ArabicRepairComparison? comparison;

    internal bool ChangedProject { get; private set; }

    private sealed record RowItem(Unit Unit, string Label);
    private sealed record HistoryRow(ArabicRepairHistoryEntry Entry, string Label);
    private sealed record FontOption(FontFamily? Family, string Label);

    private Unit? SelectedUnit => (rows.SelectedItem as RowItem)?.Unit;
    private ArabicRepairHistoryEntry? SelectedEntry => (history.SelectedItem as HistoryRow)?.Entry;

    internal ArabicInspectionWindow(string path, ArabicInspectionProject session, string? initialId,
        FontFamily? projectFont, int boxWidth, ArabicPreviewMode previewMode)
    {
        this.path = path;
        this.session = session;
        this.initialId = initialId;
        Title = L("معاينة العربية", "Arabic preview");
        Identify(this, "ArabicInspectionWindow", Title);
        Width = Math.Min(1020, SystemParameters.WorkArea.Width);
        Height = Math.Min(720, SystemParameters.WorkArea.Height);
        MinWidth = 640;
        MinHeight = 475;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FlowDirection = StudioStrings.English ? FlowDirection.LeftToRight : FlowDirection.RightToLeft;
        UseLayoutRounding = true;
        ThemeManager.AttachWindow(this);

        width.SelectedItem = ArabicPreviewFormatter.SupportedBoxWidths.Contains(boxWidth) ? boxWidth : ArabicInspection.HistoryWidth;
        mode.ItemsSource = new[] { L("منطقي", "Logical"), L("مشكّل مسبقًا", "Pre-shaped") };
        mode.SelectedIndex = previewMode == ArabicPreviewMode.Logical ? 0 : 1;
        fonts.ItemsSource = new[]
        {
            new FontOption(projectFont, projectFont is null ? L("خط التطبيق", "App font") : L("خط المشروع", "Project font")),
            new FontOption(new FontFamily("Segoe UI"), "Segoe UI"),
            new FontOption(new FontFamily("Tahoma"), "Tahoma")
        };
        fonts.DisplayMemberPath = nameof(FontOption.Label);
        fonts.SelectedIndex = 0;
        width.SelectionChanged += (_, _) => RenderPreview();
        mode.SelectionChanged += (_, _) => RenderPreview();
        fonts.SelectionChanged += (_, _) => RenderPreview();

        var layout = DialogLayout.Create(Title, L(
            "قارن اتجاه النص والتفافه وتغطية الخط. هذه معاينة في Locara؛ تحقّق من النتيجة داخل اللعبة.",
            "Compare text direction, wrapping and font coverage. This is a Locara preview. Check the result in the game."));
        var footer = DialogLayout.AddFooter(layout);
        Button close = DialogLayout.CancelButton();
        close.Content = L("إغلاق", "Close");
        Identify(close, "ArabicInspectionClose", (string)close.Content);
        footer.Children.Add(close);
        Identify(feedback, "ArabicInspectionFeedback", L("نتيجة العملية", "Operation result"));
        AutomationProperties.SetLiveSetting(feedback, AutomationLiveSetting.Polite);
        DockPanel.SetDock(feedback, Dock.Bottom);
        layout.Children.Add(feedback);

        var tabs = new TabControl();
        Identify(tabs, "ArabicInspectionTabs", L("المعاينة والسجل", "Preview and history"));
        tabs.Items.Add(Tab("ArabicInspectionPreviewTab", L("معاينة الأسطر", "Line preview"), BuildPreview()));
        tabs.Items.Add(Tab("ArabicInspectionHistoryTab", L("سجل الإصلاحات", "Repair history"), BuildHistory()));
        layout.Children.Add(tabs);
        Content = layout;

        ContentRendered += async (_, _) =>
        {
            if (ready) return;
            ready = true;
            await Operate(async () =>
            {
                await LoadPage(initialId, includeSelected: true);
                await LoadHistory();
            });
        };
        Closing += (_, args) => args.Cancel = writing;
        Closed += (_, _) => closed = true;
    }

    private UIElement BuildPreview()
    {
        var browser = new DockPanel();
        var searchBar = new DockPanel { Margin = new(0, 0, 0, 4) };
        var find = new Button();
        SetupButton(find, "ArabicInspectionSearchButton", L("بحث", "Search"), async () => await Search());
        DockPanel.SetDock(find, Dock.Right);
        searchBar.Children.Add(find);
        Identify(search, "ArabicInspectionSearch", L("ابحث في أسطر المشروع", "Search project lines"));
        search.KeyDown += async (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            await Search();
        };
        searchBar.Children.Add(search);
        DockPanel.SetDock(searchBar, Dock.Top);
        browser.Children.Add(searchBar);

        var pages = new StackPanel();
        var pageButtons = new WrapPanel();
        SetupButton(previous, "ArabicInspectionPrevious", L("السابق", "Previous"), async () => await MovePage(-1));
        SetupButton(next, "ArabicInspectionNext", L("التالي", "Next"), async () => await MovePage(1));
        pageButtons.Children.Add(previous);
        pageButtons.Children.Add(next);
        pages.Children.Add(pageButtons);
        pages.Children.Add(page);
        DockPanel.SetDock(pages, Dock.Bottom);
        browser.Children.Add(pages);
        Identify(rows, "ArabicInspectionRows", L("أسطر المشروع", "Project lines"));
        rows.DisplayMemberPath = nameof(RowItem.Label);
        rows.FlowDirection = FlowDirection.LeftToRight;
        ScrollViewer.SetHorizontalScrollBarVisibility(rows, ScrollBarVisibility.Disabled);
        rows.SelectionChanged += (_, _) => RenderPreview();
        browser.Children.Add(rows);

        var inspector = new StackPanel();
        var options = new WrapPanel { Margin = new(0, 0, 0, 8) };
        options.Children.Add(InlineLabel(width, "ArabicInspectionWidth", L("العرض بالمحارف", "Width in characters")));
        options.Children.Add(InlineLabel(mode, "ArabicInspectionMode", L("طريقة العرض", "Rendering")));
        options.Children.Add(InlineLabel(fonts, "ArabicInspectionFont", L("الخط", "Font")));
        inspector.Children.Add(options);
        inspector.Children.Add(details);
        inspector.Children.Add(Columns(
            Labeled(original, "ArabicInspectionSource", L("النص الأصلي", "Source")),
            Labeled(translation, "ArabicInspectionCurrent", L("الترجمة المحفوظة", "Saved translation"))));
        preview.FontSize = 17;
        preview.TextWrapping = TextWrapping.NoWrap;
        preview.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        inspector.Children.Add(Labeled(preview, "ArabicInspectionPreview", L("معاينة العرض", "Rendered preview")));
        Identify(diagnostics, "ArabicInspectionDiagnostics", L("ملاحظات المعاينة", "Preview findings"));
        diagnostics.Margin = new(0, 4, 0, 8);
        inspector.Children.Add(diagnostics);
        inspector.Children.Add(Labeled(proposal, "ArabicInspectionProposal", L("الترجمة بعد الإصلاح المقترح", "Translation after proposed repair")));
        SetupButton(apply, "ArabicInspectionApply", L("حفظ هذا الإصلاح كمسودة", "Save this repair as draft"), async () => await ApplyRepair());
        apply.IsEnabled = false;
        apply.HorizontalAlignment = HorizontalAlignment.Left;
        apply.SetResourceReference(StyleProperty, "PrimaryButtonStyle");
        inspector.Children.Add(apply);

        return Split(browser, Scroll(inspector));
    }

    private UIElement BuildHistory()
    {
        Identify(history, "ArabicInspectionHistory", L("الإصلاحات المحفوظة", "Saved repairs"));
        history.DisplayMemberPath = nameof(HistoryRow.Label);
        ScrollViewer.SetHorizontalScrollBarVisibility(history, ScrollBarVisibility.Disabled);
        history.SelectionChanged += async (_, _) => await LoadComparison();
        var body = new StackPanel();
        body.Children.Add(MessageText(L(
            $"يعرض السجل آخر {ArabicInspectionProject.HistoryLimit} إصلاحًا محفوظًا في المشروع. اختر إصلاحًا للمقارنة.",
            $"The project keeps its latest {ArabicInspectionProject.HistoryLimit} saved repairs. Select one to compare.")));
        Identify(historyDetails, "ArabicInspectionHistoryDetails", L("ملخص المقارنة", "Comparison summary"));
        body.Children.Add(historyDetails);
        body.Children.Add(Columns(
            Labeled(before, "ArabicInspectionHistoryBefore", L("قبل الإصلاح", "Before repair")),
            Labeled(after, "ArabicInspectionHistoryAfter", L("بعد الإصلاح", "After repair"))));
        SetupButton(undo, "ArabicInspectionUndo", L("تراجع عن الإصلاح المحدد", "Undo selected repair"), async () => await UndoRepair());
        undo.IsEnabled = false;
        undo.HorizontalAlignment = HorizontalAlignment.Left;
        body.Children.Add(undo);
        return Split(history, Scroll(body));
    }

    private async Task Search()
    {
        if (busy) return;
        offset = 0;
        query = search.Text.Trim();
        await Operate(() => LoadPage());
    }

    private async Task MovePage(int direction)
    {
        if (busy || (direction > 0 && !hasNext) || (direction < 0 && offset == 0)) return;
        offset = Math.Max(0, offset + direction * ArabicInspectionProject.PageSize);
        await Operate(() => LoadPage());
    }

    private async Task LoadPage(string? selectedId = null, bool includeSelected = false)
    {
        var result = await Read(project =>
        {
            var batch = session.ReadPage(project, query, offset);
            var units = batch.Rows.AsEnumerable();
            if (includeSelected && selectedId != null && !batch.Rows.Any(unit => unit.Id == selectedId) &&
                session.ReadUnit(project, selectedId) is { } selected)
                units = units.Prepend(selected);
            return (Rows: units.ToArray(), batch.HasNext);
        });
        if (closed) return;
        hasNext = result.HasNext;
        var items = result.Rows.Select(unit => new RowItem(unit, Compact($"{unit.Path} · {unit.Locator}"))).ToArray();
        rows.ItemsSource = items;
        if (items.Length == 0)
        {
            page.Text = L("لا توجد أسطر في هذه الصفحة.", "No lines on this page.");
        }
        else
        {
            rows.SelectedItem = items.FirstOrDefault(item => item.Unit.Id == selectedId) ?? items[0];
            rows.ScrollIntoView(rows.SelectedItem);
            page.Text = L($"الصفحة {offset / ArabicInspectionProject.PageSize + 1}", $"Page {offset / ArabicInspectionProject.PageSize + 1}");
        }
        UpdateActions();
    }

    private async Task LoadHistory(Guid? selectId = null)
    {
        var entries = await Read(session.ReadHistory);
        if (closed) return;
        var items = entries.Select(entry => new HistoryRow(entry,
            $"{entry.SavedAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)} · {Compact(entry.Location)} · " +
            (entry.UndoneAt.HasValue ? L("تم التراجع", "Undone") : RepairLabel(entry.Kind)))).ToArray();
        history.ItemsSource = items;
        history.SelectedItem = items.FirstOrDefault(item => item.Entry.Id == selectId) ?? items.FirstOrDefault();
        if (items.Length == 0) historyDetails.Text = L("لا توجد إصلاحات محفوظة بعد.", "No saved repairs yet.");
    }

    private async Task LoadComparison()
    {
        int request = ++historySelection;
        var entry = SelectedEntry;
        comparison = null;
        SetText(before, "");
        SetText(after, "");
        UpdateActions();
        if (entry == null) return;
        historyDetails.Text = $"{RepairLabel(entry.Kind)}\n" +
            L($"قبل الإصلاح: {Metrics(entry.Before)}\nبعد الإصلاح: {Metrics(entry.After)}",
                $"Before: {Metrics(entry.Before)}\nAfter: {Metrics(entry.After)}");
        try
        {
            var latest = await Read(project => session.Compare(project, entry.Id));
            if (closed || request != historySelection) return;
            comparison = latest;
            if (latest == null)
                historyDetails.Text += "\n" + L(
                    "تغيّر السطر أو نطاق الفحص. يعرض السجل القياسات المحفوظة.",
                    "The line or scan scope changed. The saved measurements are available.");
            else
            {
                SetText(before, latest.Before);
                SetText(after, latest.After);
            }
            UpdateActions();
        }
        catch (Exception)
        {
            if (!closed && request == historySelection) ShowError();
        }
    }

    private async Task ApplyRepair()
    {
        if (busy || SelectedUnit is not { } unit || suggested is not { } repair) return;
        await Operate(async () =>
        {
            bool saved = await Write(project => session.Apply(project, unit, repair));
            ChangedProject |= saved;
            if (closed) return;
            feedback.Text = saved
                ? L("حُفظ الإصلاح كمسودة وأُضيف إلى السجل.", "Repair saved as a draft and added to history.")
                : L("تغيّر السطر أو نطاق الفحص. حُدِّثت المعاينة.", "The line or scan scope changed. The preview was refreshed.");
            await LoadPage(unit.Id, includeSelected: true);
            await LoadHistory();
        });
    }

    private async Task UndoRepair()
    {
        if (busy || SelectedEntry is not { } entry || comparison is not { CanUndo: true }) return;
        await Operate(async () =>
        {
            bool undone = await Write(project => session.Undo(project, entry.Id));
            ChangedProject |= undone;
            if (closed) return;
            feedback.Text = undone
                ? L("استُعيدت المسودة السابقة.", "The previous draft was restored.")
                : L("تغيّر السطر أو نطاق الفحص وتعذّر التراجع.", "The line or scan scope changed and the repair could not be undone.");
            string? selectedId = SelectedUnit?.Id;
            await LoadPage(selectedId, includeSelected: true);
            await LoadHistory(entry.Id);
        });
    }

    private async Task Operate(Func<Task> operation)
    {
        if (busy || closed) return;
        busy = true;
        UpdateActions();
        try { await operation(); }
        catch (Exception) { if (!closed) ShowError(); }
        finally
        {
            busy = false;
            if (!closed) UpdateActions();
        }
    }

    private void ShowError() =>
        feedback.Text = L("تعذّر إكمال العملية. أعد فتح المعاينة وحاول مجددًا.", "The operation could not finish. Reopen the preview and try again.");

    private Task<T> Read<T>(Func<ProjectStore, T> action) => Task.Run(() =>
    {
        using var project = ProjectStore.OpenReadOnly(path);
        return action(project);
    });

    private async Task<bool> Write(Func<ProjectStore, bool> action)
    {
        writing = true;
        try
        {
            return await Task.Run(() =>
            {
                using var project = new ProjectStore(path, commandTimeout: 1);
                return action(project);
            });
        }
        finally { writing = false; }
    }

    private void UpdateActions()
    {
        apply.IsEnabled = !busy && suggested != null;
        undo.IsEnabled = !busy && comparison is { CanUndo: true };
        previous.IsEnabled = !busy && offset > 0;
        next.IsEnabled = !busy && hasNext;
    }
}
