using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Locara.Core;

namespace Locara.Desktop;

public partial class MainWindow
{
    private async void ShowDialogueReview()
    {
        if (projectPath is not { } path || work != null || openingProject || preparingTeam || updatingFiles) return;
        DialogueReviewSession? session = null;
        await Run(async cancellation =>
        {
            Notify(L("جارٍ فحص الحوار والترجمة السفلية…", "Checking dialogue and subtitles…"), NoticeKind.Progress);
            session = await Task.Run(() =>
            {
                using var project = ProjectStore.OpenReadOnly(path);
                return DialogueReviewSession.Read(project, cancellation);
            }, cancellation);
            cancellation.ThrowIfCancellationRequested();
        });
        if (session == null || !IsLoaded || projectPath != path || work != null
            || noticeKind is NoticeKind.Cancelled or NoticeKind.Error)
            return;
        var dialog = new DialogueReviewWindow(path, session) { Owner = this };
        dialog.ShowDialog();
        if (!dialog.ChangedProject || !IsLoaded || path != projectPath) return;
        InvalidateEditorCategoryCache();
        await RefreshRows(rememberView: true);
        if (!IsLoaded || path != projectPath) return;
        UpdateOverview();
        RefreshQaGate();
        SchedulePreRunCostEstimate();
    }
}

internal sealed class DialogueReviewWindow : Window
{
    private readonly string path;
    private readonly DialogueReviewSession session;
    private readonly ListBox findings = new();
    private readonly TextBox source = ReadBox();
    private readonly TextBox target = ReadBox();
    private readonly TextBox proposal = ReadBox();
    private readonly TextBox rendered = ReadBox();
    private readonly TextBlock details = WrapText();
    private readonly TextBlock feedback = WrapText();
    private readonly TextBlock location = WrapText();
    private readonly Button select = new();
    private readonly Button reject = new();
    private readonly Button accept = new();
    private readonly Button undo = new();
    private readonly HashSet<string> included = new(StringComparer.Ordinal);
    private readonly HashSet<string> rejected = new(StringComparer.Ordinal);
    private readonly HashSet<string> applied = new(StringComparer.Ordinal);
    private readonly HashSet<string> undone = new(StringComparer.Ordinal);
    private readonly HashSet<string> unavailable = new(StringComparer.Ordinal);
    internal bool ChangedProject { get; private set; }

    internal DialogueReviewWindow(string path, DialogueReviewSession session)
    {
        this.path = path;
        this.session = session;
        Title = L("مراجعة الحوار", "Dialogue review");
        Identify(this, "DialogueReviewWindow", Title);
        Width = Math.Min(1000, SystemParameters.WorkArea.Width);
        Height = Math.Min(750, SystemParameters.WorkArea.Height);
        MinWidth = 440;
        MinHeight = 440;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FlowDirection = StudioStrings.English ? FlowDirection.LeftToRight : FlowDirection.RightToLeft;
        UseLayoutRounding = true;
        ThemeManager.AttachWindow(this);

        var layout = DialogLayout.Create(Title, L(
            "تُستثنى الأسطر المنبّه عليها من الاعتماد الآمن. راجع البنية أولًا، وتحقّق من المعنى في السياق.",
            "Flagged lines are excluded from safe approval. Check structural issues first and verify meaning in context."));
        var footer = DialogLayout.AddFooter(layout);
        AddButton(footer, select, "DialogueSelect", L("تحديد المقترح", "Select proposal"), ToggleSelection);
        AddButton(footer, reject, "DialogueReject", L("رفض المقترح", "Reject proposal"), RejectProposal);
        AddButton(footer, accept, "DialogueAccept", L("حفظ المحدد كمسودات", "Save selected as drafts"), () => Edit(undoChanges: false));
        accept.SetResourceReference(StyleProperty, "PrimaryButtonStyle");
        AddButton(footer, undo, "DialogueUndo", L("تراجع عن آخر حفظ", "Undo last save"), () => Edit(undoChanges: true));
        var close = new Button { IsCancel = true, Content = L("إغلاق", "Close") };
        Identify(close, "DialogueClose", close.Content.ToString()!);
        close.SetResourceReference(StyleProperty, "GhostButtonStyle");
        footer.Children.Add(close);

        DockPanel.SetDock(feedback, Dock.Bottom);
        feedback.Margin = new Thickness(0, 8, 0, 0);
        AutomationProperties.SetLiveSetting(feedback, AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(feedback, "DialogueReviewFeedback");
        layout.Children.Add(feedback);

        Identify(findings, "DialogueFindings", L("أسطر الحوار التي تحتاج إلى مراجعة", "Dialogue lines to review"));
        findings.MaxHeight = 120;
        findings.Margin = new Thickness(0, 0, 0, 8);
        findings.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
        findings.SelectionChanged += (_, _) => RenderSelection();
        DockPanel.SetDock(findings, Dock.Top);
        layout.Children.Add(findings);
        RefreshList();

        var body = new StackPanel();
        body.Children.Add(location);
        body.Children.Add(details);
        details.Margin = new Thickness(0, 4, 0, 10);
        var comparison = new Grid();
        comparison.ColumnDefinitions.Add(new ColumnDefinition());
        comparison.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        comparison.ColumnDefinitions.Add(new ColumnDefinition());
        AddPanel(comparison, 0, WithLabel(source, "DialogueSource", L("الأصل", "Source")));
        AddPanel(comparison, 2, WithLabel(target, "DialogueCurrentTarget", L("الترجمة الحالية", "Current translation")));
        body.Children.Add(comparison);
        body.Children.Add(WithLabel(proposal, "DialogueProposedTarget", L("مقترح المسافات بين الأسطر", "Proposed blank-line spacing")));
        body.Children.Add(WithLabel(rendered, "DialoguePreview", L("معاينة تقريبية · 45 محرفًا", "Approximate preview · 45 characters")));
        layout.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = layout;
        if (findings.Items.Count == 0)
            feedback.Text = L("لم تُكتشف ملاحظات في الحوار.", "No dialogue findings.");
        else
            findings.SelectedIndex = 0;
        RenderSelection();
    }

    private sealed record Finding(DialogueReviewItem Item, string Label);

    private DialogueReviewItem? Selected => (findings.SelectedItem as Finding)?.Item;

    private void RefreshList()
    {
        string? selected = Selected?.Unit.Id;
        findings.DisplayMemberPath = nameof(Finding.Label);
        findings.ItemsSource = session.Items.Select(item =>
        {
            string id = item.Unit.Id;
            string state = applied.Contains(id) ? L("مسودة محفوظة", "Draft saved")
                : undone.Contains(id) ? L("استُعيدت المسودة", "Draft restored")
                : unavailable.Contains(id) ? L("تغيّر السطر أو نطاق المراجعة", "Line or review scope changed")
                : rejected.Contains(id) ? L("مقترح مرفوض", "Proposal rejected")
                : included.Contains(id) ? L("مقترح محدّد", "Proposal selected")
                : item.HasStructuralIssue ? L("بنية", "Structure") : L("تنبيه", "Warning");
            string label = $"{state} · {IssueLabel(item.Issues[0].Kind)} · {item.Unit.Locator}";
            return new Finding(item, label);
        }).ToArray();
        if (selected != null)
            findings.SelectedItem = findings.Items.OfType<Finding>().FirstOrDefault(finding => finding.Item.Unit.Id == selected);
    }

    private void RenderSelection()
    {
        var item = Selected;
        string? id = item?.Unit.Id;
        bool saved = id != null && applied.Contains(id);
        bool stale = id != null && unavailable.Contains(id);
        bool hasProposal = item?.ProposedTarget != null && id != null && !saved && !stale && !undone.Contains(id);
        bool canSelect = hasProposal && !rejected.Contains(id!);
        string current = stale ? "" : saved ? item!.ProposedTarget! : item?.Unit.Target ?? "";
        SetText(source, item?.Unit.Source ?? "");
        SetText(target, current);
        SetText(proposal, hasProposal ? item!.ProposedTarget! : "");
        if (proposal.Parent is FrameworkElement proposalPanel)
            proposalPanel.Visibility = hasProposal ? Visibility.Visible : Visibility.Collapsed;

        string previewText = hasProposal && canSelect ? item!.ProposedTarget! : current;
        var preview = ArabicPreviewFormatter.Format(previewText, DialogueQuality.PreviewWidth, ArabicPreviewMode.Logical, session.Engine);
        SetText(rendered, preview.DisplayText);

        location.Text = item == null ? "" : $"{item.Unit.Path} · {item.Unit.Locator}";
        location.FlowDirection = FlowDirection.LeftToRight;
        details.Text = item == null ? "" : string.Join('\n', item.Issues.Select(issue =>
            $"{(issue.BlocksReview ? L("بنية", "Structure") : L("تنبيه", "Warning"))} · {IssueLabel(issue.Kind)}" +
            (issue.Evidence.Length == 0 ? "" : "\n" + issue.Evidence)));
        if (stale)
            details.Text += "\n" + L("أعد فتح المراجعة لقراءة المسودة الحالية.", "Reopen the review to read the current draft.");
        if (item?.Unit.Status == "approved")
            details.Text += "\n" + L("سطر معتمد ومحمي من التعديل هنا.", "Approved line. Editing is disabled here.");
        select.IsEnabled = canSelect;
        string selectLabel = id != null && included.Contains(id)
            ? L("إلغاء تحديد المقترح", "Deselect proposal") : L("تحديد المقترح", "Select proposal");
        select.Content = selectLabel;
        AutomationProperties.SetName(select, selectLabel);
        reject.IsEnabled = hasProposal;
        string rejectLabel = id != null && rejected.Contains(id)
            ? L("إعادة عرض المقترح", "Reconsider proposal") : L("رفض المقترح", "Reject proposal");
        reject.Content = rejectLabel;
        AutomationProperties.SetName(reject, rejectLabel);
        accept.IsEnabled = included.Count > 0;
        accept.Content = L($"حفظ المحدد كمسودات ({included.Count})", $"Save selected as drafts ({included.Count})");
        AutomationProperties.SetName(accept, accept.Content.ToString()!);
        undo.IsEnabled = session.CanUndo;
    }

    private void ToggleSelection()
    {
        if (Selected == null || !select.IsEnabled) return;
        string id = Selected.Unit.Id;
        if (!included.Add(id)) included.Remove(id);
        RefreshList();
        RenderSelection();
    }

    private void RejectProposal()
    {
        if (Selected == null || !reject.IsEnabled) return;
        string id = Selected.Unit.Id;
        included.Remove(id);
        if (rejected.Add(id)) feedback.Text = L("رُفض المقترح في هذه المراجعة.", "Proposal rejected for this review.");
        else
        {
            rejected.Remove(id);
            feedback.Text = "";
        }
        RefreshList();
        RenderSelection();
    }

    private void Edit(bool undoChanges)
    {
        try
        {
            using var store = new ProjectStore(path);
            var result = undoChanges ? session.Undo(store) : session.Accept(store, included);
            unavailable.UnionWith(result.SkippedIds);
            applied.ExceptWith(result.SkippedIds);
            if (undoChanges)
            {
                // A restored line has a newer revision even when its original text is identical.
                applied.ExceptWith(result.ChangedIds);
                undone.UnionWith(result.ChangedIds);
            }
            else
            {
                applied.UnionWith(result.ChangedIds);
                included.Clear();
            }
            ChangedProject |= result.ChangedIds.Count > 0;
            feedback.Text = undoChanges
                ? L($"أُعيدت {result.ChangedIds.Count} مسودة. تعذّر التراجع عن {result.Skipped}.",
                    $"Restored {result.ChangedIds.Count} drafts. Could not undo {result.Skipped}.")
                : L($"حُفظت {result.ChangedIds.Count} مسودة. تُخطّيت {result.Skipped} من الأسطر التي تغيّرت.",
                    $"Saved {result.ChangedIds.Count} drafts. Skipped {result.Skipped} changed lines.");
            RefreshList();
            RenderSelection();
        }
        catch (Exception error)
        {
            feedback.Text = StudioStrings.Error(error);
        }
    }

    private static void AddButton(Panel panel, Button button, string id, string label, Action click)
    {
        button.Content = label;
        Identify(button, id, label);
        button.Click += (_, _) => click();
        panel.Children.Add(button);
    }

    private static StackPanel WithLabel(TextBox box, string id, string label)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        var caption = new Label { Content = label, Target = box };
        panel.Children.Add(caption);
        panel.Children.Add(box);
        Identify(box, id, label);
        return panel;
    }

    private static void AddPanel(Grid grid, int column, FrameworkElement panel)
    {
        Grid.SetColumn(panel, column);
        grid.Children.Add(panel);
    }

    private static TextBlock WrapText() => new() { TextWrapping = TextWrapping.Wrap };

    private static TextBox ReadBox() => new()
    {
        IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MinHeight = 68, MaxHeight = 144
    };

    private static void SetText(TextBox box, string text)
    {
        box.Text = text;
        box.FlowDirection = ArabicTextEngine.HasArabic(text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
    }

    private static void Identify(DependencyObject target, string id, string name)
    {
        AutomationProperties.SetAutomationId(target, id);
        AutomationProperties.SetName(target, name);
    }

    private static string L(string ar, string en) => StudioStrings.L(ar, en);

    private static string IssueLabel(DialogueIssueKind kind) => kind switch
    {
        DialogueIssueKind.BlankTranslation => L("ترجمة فارغة", "Blank translation"),
        DialogueIssueKind.BlankLines => L("تغيّر مواضع الأسطر الفارغة أو عددها", "Blank lines moved or changed"),
        DialogueIssueKind.MissingSpeaker => L("تسمية متحدث ناقصة", "Missing speaker label"),
        DialogueIssueKind.SpeakerOrder => L("تغيّر ترتيب تسميات المتحدثين", "Speaker labels changed order"),
        DialogueIssueKind.Placeholder => L("تغيّرت الرموز المحمية", "Protected placeholders changed"),
        DialogueIssueKind.RichText => L("تغيّرت وسوم التنسيق أو صارت غير متداخلة بشكل صحيح", "Rich-text tags changed or became misnested"),
        DialogueIssueKind.PossibleOmission => L("احتمال حذف جزء من الحوار أو تغيّر تفصيل", "Possible omission or changed detail"),
        DialogueIssueKind.PossibleMisplacement => L("قد تكون الترجمة من سطر آخر", "Translation may belong to another line"),
        DialogueIssueKind.DuplicateTarget => L("ترجمة مطابقة لأصل مختلف", "Identical translation for a different source"),
        DialogueIssueKind.Length => L("تفاوت كبير في الطول", "Large length difference"),
        DialogueIssueKind.Untranslated => L("النص مطابق للأصل", "Text matches the source"),
        DialogueIssueKind.Glossary => L("اختلاف عن المعجم", "Glossary mismatch"),
        DialogueIssueKind.MixedDirection => L("تحقّق من اتجاه النص المختلط", "Check mixed-direction rendering"),
        DialogueIssueKind.Punctuation => L("تغيّرت علامة نهاية الجملة", "Sentence-ending punctuation changed"),
        DialogueIssueKind.Layout => L("قد يتجاوز السطر العرض المتاح", "Line may exceed the available width"),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}
