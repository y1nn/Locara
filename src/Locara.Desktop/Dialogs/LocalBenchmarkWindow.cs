using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Locara.Core;

namespace Locara.Desktop;

internal sealed class LocalBenchmarkWindow : Window
{
    internal LocalBenchmarkWindow(Window owner, string title, ProviderOptions? options, int selectedWorkers)
    {
        var panel = new StackPanel();
        DialogUiHelpers.ConfigureToolWindow(this, owner, title, "Benchmark", panel, 720, 540);
        if (options == null)
        {
            panel.Children.Add(DialogUiHelpers.CreateToolText(L("اختر نموذجًا محليًا من إعدادات OpenAI-compatible وتحقق من مهلة الاتصال والميزانية.",
                "Select a local OpenAI-compatible model in Settings and check the timeout and budget.")));
            return;
        }
        panel.Children.Add(DialogUiHelpers.CreateToolText(L("يستخدم القياس نصوصًا اصطناعية فقط على الاتصال المحلي المختار، بحد أقصى 25 طلبًا يشمل التهيئة ضمن ميزانيتك. قد يحوّل الخادم المحلي الطلبات إلى خدمة مدفوعة. لا يغيّر القياس إعداداتك.",
            "Uses synthetic lines only on the selected loopback connection, up to 25 requests including warm-up within your budget. A local proxy may forward to a paid service. Settings stay unchanged.")));
        panel.Children.Add(DialogUiHelpers.CreateToolText(L("أقصى عدد للعمال في الاختبار", "Worker limit for this test")));
        var workers = new ComboBox { ItemsSource = new[] { 1, 2, 4 }, SelectedIndex = selectedWorkers >= 4 ? 2 : selectedWorkers >= 2 ? 1 : 0 };
        AutomationProperties.SetAutomationId(workers, "BenchmarkWorkers");
        panel.Children.Add(workers);
        var log = new TextBox
        {
            IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Height = 192, Margin = new Thickness(0, 10, 0, 4)
        };
        AutomationProperties.SetAutomationId(log, "BenchmarkResults");
        var status = DialogUiHelpers.CreateToolText(L("يُقاس الثبات بأربع محاولات ناجحة دون تجاوز ثلاثة أضعاف زمن الاستجابة الوسيط.",
            "Stable means four successful requests with peak latency at most three times the median."));
        AutomationProperties.SetAutomationId(status, "BenchmarkStatus");
        CancellationTokenSource? active = null;
        var actions = new WrapPanel();
        var cancel = DialogUiHelpers.CreateToolButton(L("إيقاف", "Stop"), "BenchmarkCancel", (_, _) => active?.Cancel());
        cancel.IsEnabled = false;
        var start = DialogUiHelpers.CreateToolButton(L("بدء القياس المحلي", "Start local benchmark"), "BenchmarkStart", async (s, _) =>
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
                if (result.Trials.LastOrDefault()?.FirstError is { } error) message += " " + ProviderErrorSanitizer.Describe(error, StudioStrings.English);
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
        Closed += (_, _) => active?.Cancel();
    }

    private static string L(string ar, string en) => StudioStrings.L(ar, en);
}
