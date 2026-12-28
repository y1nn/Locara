using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Locara.Core;

namespace Locara.Desktop;

public partial class MainWindow
{
    private Window ToolWindow(string title, string id, Panel panel, double width = 660, double height = 540)
    {
        var window = new Window
        {
            Owner = this, Title = title, Width = width, Height = height, MinWidth = 390, MinHeight = 340,
            FlowDirection = FlowDirection, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new ScrollViewer { Content = panel, Padding = new Thickness(20), VerticalScrollBarVisibility = ScrollBarVisibility.Auto }
        };
        AutomationProperties.SetAutomationId(window, id);
        ThemeManager.AttachWindow(window);
        return window;
    }

    private static TextBlock ToolText(string value) => new()
    {
        Text = value, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8)
    };

    private static Button ToolButton(string value, string id, RoutedEventHandler action)
    {
        var button = new Button { Content = value, Margin = new Thickness(0, 4, 6, 4) };
        AutomationProperties.SetAutomationId(button, id);
        button.Click += action;
        return button;
    }

    private async void QualityToolsClick(object sender, RoutedEventArgs e)
    {
        var panel = new StackPanel();
        var dialog = ToolWindow((string)FindResource("UiQualityTools"), "QualityTools", panel, 490, 550);
        string? selected = null;
        if (projectPath == null) panel.Children.Add(ToolText(L("افتح مشروعًا لاستخدام أدواته.", "Open a project to use its tools.")));
        foreach (var (tag, key) in new[] { ("guide", "UiProjectGuide"), ("coverage", "UiScanCoverage"), ("roles", "UiRoleModels"),
            ("dialogue", "UiDialogueReview"), ("preview", "UiArabicInspection"), ("evidence", "UiEvidence"),
            ("memory", "UiWorldMemory"), ("benchmark", "UiLocalBenchmark"), ("output", "UiVerifyOutput") })
        {
            var button = ToolButton((string)FindResource(key), key, (_, _) => { selected = tag; dialog.Close(); });
            button.IsEnabled = projectPath != null || tag == "benchmark";
            panel.Children.Add(button);
        }
        dialog.ShowDialog();
        if (selected != null) await OpenQualityTool(selected);
    }

    private async void QualityToolClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag }) await OpenQualityTool(tag);
    }

    private async Task OpenQualityTool(string tag)
    {
        if (work != null || openingProject || preparingTeam)
        {
            Notify(L("انتظر انتهاء المهمة الحالية.", "Wait for the current task to finish."), NoticeKind.Warning);
            return;
        }
        try
        {
            if (tag == "benchmark") { ShowLocalBenchmark(); return; }
            if (projectPath == null || !SaveEdits()) return;
            switch (tag)
            {
                case "guide": await ShowGuidedWorkflow(projectPath); break;
                case "roles": ShowRoleModels(); break;
                case "preview": OpenArabicPreview(); break;
                case "evidence": ShowEvidenceReport(projectPath); break;
                case "memory": ShowWorldMemory(projectPath); break;
                case "coverage": ShowScanCoverage(); break;
                case "dialogue": ShowDialogueReview(); break;
                case "output": ShowOutputVerification(); break;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Notify(StudioStrings.Error(ex), NoticeKind.Error); }
    }

    private void ShowWorldMemory(string path)
    {
        WorldMemory original;
        using (var store = ProjectStore.OpenReadOnly(path))
        {
            string scope = store.Get("source_scope");
            if (scope.Length == 0) { Notify(L("اختر مصدرًا أولاً.", "Choose a source first."), NoticeKind.Warning); return; }
            original = WorldMemory.Load(store, scope);
        }
        var facts = original.Facts.ToList();
        var panel = new StackPanel();
        var dialog = ToolWindow((string)FindResource("UiWorldMemory"), "WorldMemory", panel, 720, 600);
        panel.Children.Add(ToolText(L("أضف ملاحظة للمصدر الحالي. يُبحث عن الاسم أو العبارة كاملة في النص أو سياقه. اربط الأحداث السابقة بعبارة تدل على مشهد لاحق.",
            "Add a note for this source. A whole name or phrase in a line or its context triggers it. For prior events, use a cue from a later scene.")));
        string[] labels = [L("المتحدث", "Speaker"), L("العلاقة", "Relationship"), L("الأسلوب", "Style"),
            L("الموقع", "Location"), L("المصطلح", "Terminology"), L("حدث سابق", "Prior event")];
        var list = new ListBox { Height = 145 };
        AutomationProperties.SetAutomationId(list, "MemoryFacts");
        panel.Children.Add(list);
        var kind = new ComboBox { ItemsSource = labels, SelectedIndex = 0, Width = 165, Margin = new Thickness(0, 0, 8, 0) };
        AutomationProperties.SetName(kind, L("الفئة", "Category"));
        var match = new TextBox { MaxLength = 120 };
        AutomationProperties.SetAutomationId(match, "MemoryMatch");
        var note = new TextBox { MaxLength = 480, TextWrapping = TextWrapping.Wrap, Height = 66,
            AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        AutomationProperties.SetAutomationId(note, "MemoryNote");
        string matchLabel = L("الفئة والاسم أو العبارة", "Category and matching name or phrase");
        string noteLabel = L("معلومة للمترجم", "Translation reference");
        AutomationProperties.SetName(match, matchLabel);
        AutomationProperties.SetName(note, noteLabel);
        panel.Children.Add(ToolText(matchLabel));
        var row = new DockPanel();
        row.Children.Add(kind);
        row.Children.Add(match);
        panel.Children.Add(row);
        panel.Children.Add(ToolText(noteLabel));
        panel.Children.Add(note);
        var status = ToolText("");
        var share = new CheckBox { IsChecked = original.IncludeInRequests, Margin = new Thickness(0, 6, 0, 6),
            Content = ToolText(L("أسمح بإرسال الملاحظات المطابقة إلى مزوّدي ترجمة الفريق والمراجعة ومعاينة العيّنة ضمن حدود السياق.",
                "Allow matching notes to be sent to team translation, review and sample providers within the context budget.")) };
        AutomationProperties.SetAutomationId(share, "MemoryShare");
        void Refresh()
        {
            list.ItemsSource = facts.Select(f => $"{labels[(int)f.Kind]} · {f.Match} — {f.Note}").ToArray();
            list.SelectedIndex = -1;
            match.Clear();
            note.Clear();
            status.Text = L($"الملاحظات {facts.Count} من {WorldMemory.Limit}", $"{facts.Count} of {WorldMemory.Limit} notes");
        }
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedIndex < 0) return;
            var fact = facts[list.SelectedIndex];
            kind.SelectedIndex = (int)fact.Kind;
            match.Text = fact.Match;
            note.Text = fact.Note;
        };
        var actions = new WrapPanel();
        actions.Children.Add(ToolButton(L("إضافة أو تحديث المحدّد", "Add or update selected"), "MemoryApply", (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(match.Text) || string.IsNullOrWhiteSpace(note.Text) || kind.SelectedIndex < 0)
            { status.Text = L("أدخل العبارة والملاحظة.", "Enter both a phrase and a note."); return; }
            var fact = new WorldFact((WorldFactKind)kind.SelectedIndex, match.Text.Trim(), note.Text.Trim());
            if (list.SelectedIndex >= 0) facts[list.SelectedIndex] = fact;
            else if (facts.Count < WorldMemory.Limit) facts.Add(fact);
            else { status.Text = L("بلغت الحد الأقصى.", "Note limit reached."); return; }
            Refresh();
        }));
        actions.Children.Add(ToolButton(L("جديد", "New"), "MemoryNew", (_, _) => Refresh()));
        actions.Children.Add(ToolButton(L("حذف المحدّد", "Remove selected"), "MemoryRemove", (_, _) =>
        {
            if (list.SelectedIndex >= 0) { facts.RemoveAt(list.SelectedIndex); Refresh(); }
        }));
        panel.Children.Add(actions);
        panel.Children.Add(share);
        panel.Children.Add(status);
        panel.Children.Add(ToolButton(L("حفظ القائمة", "Save list"), "MemorySave", (_, _) =>
        {
            var selected = list.SelectedIndex >= 0 ? facts[list.SelectedIndex] : null;
            if ((selected?.Match ?? "") != match.Text || (selected?.Note ?? "") != note.Text ||
                (selected != null && kind.SelectedIndex != (int)selected.Kind))
            { status.Text = L("أضف الملاحظة أو حدّثها أولاً.", "Add or update the note first."); return; }
            try
            {
                using var project = new ProjectStore(path);
                var edited = original with { Facts = facts.ToArray(), IncludeInRequests = share.IsChecked == true };
                if (projectPath != path || !edited.TrySave(project, original))
                { status.Text = L("تغيّر المشروع. افتح القائمة مجددًا.", "The project changed. Reopen the list."); return; }
                dialog.Close();
                Notify(L("حُفظت ذاكرة المصدر.", "Source memory saved."), NoticeKind.Success);
            }
            catch (Exception ex) { status.Text = StudioStrings.Error(ex); }
        }));
        Refresh();
        dialog.ShowDialog();
    }

    private void ShowLocalBenchmark()
    {
        var panel = new StackPanel();
        var dialog = ToolWindow((string)FindResource("UiLocalBenchmark"), "Benchmark", panel, 720, 540);
        ProviderOptions? options = null;
        try
        {
            var candidate = ReadProvider();
            if (LocalBenchmark.Supports(candidate)) options = candidate;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or SetupException) { }
        if (options == null)
        {
            panel.Children.Add(ToolText(L("اختر نموذجًا محليًا من إعدادات OpenAI-compatible وتحقق من مهلة الاتصال والميزانية.",
                "Select a local OpenAI-compatible model in Settings and check the timeout and budget.")));
            dialog.ShowDialog();
            return;
        }
        panel.Children.Add(ToolText(L("يستخدم القياس نصوصًا اصطناعية فقط على الاتصال المحلي المختار، بحد أقصى 25 طلبًا يشمل التهيئة ضمن ميزانيتك. قد يحوّل الخادم المحلي الطلبات إلى خدمة مدفوعة. لا يغيّر القياس إعداداتك.",
            "Uses synthetic lines only on the selected loopback connection, up to 25 requests including warm-up within your budget. A local proxy may forward to a paid service. Settings stay unchanged.")));
        panel.Children.Add(ToolText(L("أقصى عدد للعمال في الاختبار", "Worker limit for this test")));
        var workers = new ComboBox { ItemsSource = new[] { 1, 2, 4 }, SelectedIndex = SelectedWorkers() >= 4 ? 2 : SelectedWorkers() >= 2 ? 1 : 0 };
        AutomationProperties.SetAutomationId(workers, "BenchmarkWorkers");
        panel.Children.Add(workers);
        var log = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Height = 192, Margin = new Thickness(0, 10, 0, 4) };
        AutomationProperties.SetAutomationId(log, "BenchmarkResults");
        var status = ToolText(L("يُقاس الثبات بأربع محاولات ناجحة دون تجاوز ثلاثة أضعاف زمن الاستجابة الوسيط.",
            "Stable means four successful requests with peak latency at most three times the median."));
        AutomationProperties.SetAutomationId(status, "BenchmarkStatus");
        CancellationTokenSource? active = null;
        var actions = new WrapPanel();
        var cancel = ToolButton(L("إيقاف", "Stop"), "BenchmarkCancel", (_, _) => active?.Cancel());
        cancel.IsEnabled = false;
        var start = ToolButton(L("بدء القياس المحلي", "Start local benchmark"), "BenchmarkStart", async (s, _) =>
        {
            if (active != null) return;
            using var cts = new CancellationTokenSource();
            active = cts;
            var button = (Button)s;
            button.IsEnabled = workers.IsEnabled = false;
            cancel.IsEnabled = true;
            log.Clear();
            status.Text = L("القياس جارٍ…", "Benchmark running…");
            try
            {
                var progress = new Progress<BenchmarkTrial>(t =>
                {
                    if (active != cts) return;
                    string stability = t.Stable ? L("مستقر", "Stable") : L("غير مستقر", "Unstable");
                    log.AppendText(L($"عمال {t.Workers} · دفعة {t.BatchSize} · وسيط {t.MedianMs:N0} مللي ثانية · P95 {t.P95Ms:N0} · {t.LinesPerSecond:N1} سطر/ث · فشل {t.FailureRate:P0} · ",
                        $"Workers {t.Workers} · Batch {t.BatchSize} · Median {t.MedianMs:N0} ms · P95 {t.P95Ms:N0} · {t.LinesPerSecond:N1} lines/s · Failed {t.FailureRate:P0} · ") + stability + Environment.NewLine);
                    log.ScrollToEnd();
                });
                var result = await LocalBenchmark.RunAsync(options, (int)workers.SelectedItem, progress, cts.Token);
                string message = result.Suggested is { } best
                    ? L($"الاقتراح التجريبي · العمال {best.Workers} · حجم الدفعة {best.BatchSize}", $"Suggested workers {best.Workers} · Batch size {best.BatchSize}")
                    : L("لا توجد عيّنة مستقرة تكفي للاقتراح.", "No stable sample for a recommendation.");
                if (result.WarmupMs is { } ms) message += L($" · التهيئة {ms:N0} مللي ثانية", $" · Warm-up {ms:N0} ms");
                if (result.BudgetReached) message += L(" بلغ القياس حد الميزانية.", " Budget limit reached.");
                if (result.Trials.LastOrDefault()?.FirstError is { } error) message += " " + ProviderErrorSanitizer.Describe(error, English);
                status.Text = message;
            }
            catch (OperationCanceledException) { status.Text = L("توقف القياس.", "Benchmark stopped."); }
            catch (Exception) { status.Text = L("تعذّر القياس. تحقّق من الاتصال المحلي.", "Benchmark failed. Check the local connection."); }
            finally { active = null; cancel.IsEnabled = false; button.IsEnabled = workers.IsEnabled = true; }
        });
        actions.Children.Add(start);
        actions.Children.Add(cancel);
        panel.Children.Add(actions);
        panel.Children.Add(log);
        panel.Children.Add(status);
        dialog.Closed += (_, _) => active?.Cancel();
        dialog.ShowDialog();
    }
}
