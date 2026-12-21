using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Locara.Core;

namespace Locara.Desktop;

public partial class MainWindow
{
    private void ShowScanCoverage()
    {
        if (projectPath is not { } path || openingProject || work != null) return;

        string title = L("تغطية الفحص", "Scan coverage");
        var window = new Window
        {
            Owner = this,
            Title = title,
            Width = Math.Min(780, SystemParameters.WorkArea.Width),
            Height = Math.Min(720, SystemParameters.WorkArea.Height),
            MinWidth = 340,
            MinHeight = 440,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            FlowDirection = English ? FlowDirection.LeftToRight : FlowDirection.RightToLeft
        };
        ThemeManager.AttachWindow(window);
        AutomationProperties.SetAutomationId(window, "ScanCoverageWindow");

        var layout = new Grid { Margin = new Thickness(14) };
        window.Content = layout;
        foreach (var height in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star),
            GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star) })
            layout.RowDefinitions.Add(new RowDefinition { Height = height });

        var toolbar = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        Place(toolbar, 0);
        Button quick = AddButton("ScanCoverageQuick", L("نظرة سريعة", "Quick inventory"));
        Button deep = AddButton("ScanCoverageDeep", L("فحص أعمق", "Deeper inspection"));
        Button cancel = AddButton("ScanCoverageCancel", L("إيقاف الفحص", "Cancel inspection"));
        Button close = AddButton("ScanCoverageClose", L("إغلاق", "Close"));
        close.IsCancel = true;
        cancel.IsEnabled = false;

        var packagePicker = new ComboBox { Margin = new Thickness(0, 0, 0, 4), MaxDropDownHeight = 220 };
        AutomationProperties.SetAutomationId(packagePicker, "ScanCoveragePackage");
        AutomationProperties.SetName(packagePicker, L("الحزمة المعروضة", "Package to inspect"));
        Place(packagePicker, 1);
        TextBlock summary = AddText("ScanCoverageSummary", 2, 146);
        AutomationProperties.SetLiveSetting(summary, AutomationLiveSetting.Polite);
        var search = new TextBox { Margin = new Thickness(0, 0, 0, 6) };
        AutomationProperties.SetAutomationId(search, "ScanCoverageSearch");
        AutomationProperties.SetName(search, L("ابحث في المورد أو الحزمة", "Search resources or packages"));
        search.ToolTip = L("ابحث في المورد أو الحزمة", "Search resources or packages");
        Place(search, 3);

        var resources = AddList("ScanCoverageResources", L("الموارد", "Resources"), 4);
        TextBlock details = AddText("ScanCoverageResourceDetails", 5);
        var tableAndLanguage = new ComboBox { Margin = new Thickness(0, 0, 0, 4), MaxDropDownHeight = 220 };
        AutomationProperties.SetAutomationId(tableAndLanguage, "ScanCoverageTables");
        AutomationProperties.SetName(tableAndLanguage, L("الجدول واللغة المصدر", "Table and source language"));
        Place(tableAndLanguage, 6);
        var keys = AddList("ScanCoverageKeys", L("المفاتيح وحالة الاختيار", "Keys and selection status"), 7);

        CancellationTokenSource? active = null;
        ScanCoverageReport? report = null;
        bool closed = false;
        bool updatingPicker = false;
        string? scope = null;
        var resourceRows = new List<(string Label, ScanCoverageResource Resource)>();
        List<(string Label, IEnumerable<ScanCoverageKey> Keys)> groups = [];

        quick.Click += async (_, _) => await Load(ScanCoverageMode.Quick);
        deep.Click += async (_, _) => await Load(ScanCoverageMode.Deep);
        packagePicker.SelectionChanged += async (_, _) =>
        {
            if (updatingPicker || report == null || packagePicker.SelectedItem is not ComboBoxItem picked) return;
            scope = (string)picked.Tag;
            await Load(report.Mode);
        };
        cancel.Click += (_, _) => active?.Cancel();
        close.Click += (_, _) => window.Close();
        window.Closed += (_, _) =>
        {
            closed = true;
            active?.Cancel();
        };
        window.Loaded += async (_, _) => await Load(ScanCoverageMode.Quick);
        search.TextChanged += (_, _) => ShowResources();
        resources.SelectionChanged += (_, _) => ShowResource();
        tableAndLanguage.SelectionChanged += (_, _) => ShowKeys();
        window.ShowDialog();

        async Task Load(ScanCoverageMode mode)
        {
            if (active != null || closed) return;
            using var run = new CancellationTokenSource();
            active = run;
            quick.IsEnabled = deep.IsEnabled = false;
            cancel.IsEnabled = true;
            packagePicker.IsEnabled = false;
            string? requestedScope = scope;
            summary.Text = L("جارٍ قراءة مصدر المشروع…", "Reading project source…");
            try
            {
                var result = await Task.Run(() =>
                {
                    using var project = ProjectStore.OpenReadOnly(path);
                    return new ProjectService(project).InspectScanCoverage(mode, run.Token, requestedScope);
                }, run.Token);
                if (closed) return;
                run.Token.ThrowIfCancellationRequested();
                report = result;
                ShowPackages(result);
                ShowSummary(result);
                ShowResources();
            }
            catch (OperationCanceledException)
            {
                if (!closed) summary.Text = L("توقف الفحص. بقيت النتائج السابقة، إن وُجدت.", "Inspection cancelled. Previous results remain visible if available.");
            }
            catch (Exception)
            {
                if (!closed) summary.Text = L("تعذّرت قراءة مصدر المشروع أو بيانات فحصه.", "Could not read the project source or its scan data.");
            }
            finally
            {
                active = null;
                if (!closed)
                {
                    quick.IsEnabled = deep.IsEnabled = true;
                    cancel.IsEnabled = false;
                    packagePicker.IsEnabled = report?.Packages.Count > 0;
                    if (report != null && report.Scope != scope && scope != null)
                    {
                        scope = report.Scope;
                        ShowPackages(report);
                    }
                }
            }
        }

        void ShowPackages(ScanCoverageReport result)
        {
            updatingPicker = true;
            packagePicker.Items.Clear();
            if (result.Packages.Count > 0)
            {
                packagePicker.Items.Add(new ComboBoxItem { Tag = "", Content = L("الملفات المفتوحة في المجلد", "Loose files in the folder") });
                foreach (var package in result.Packages)
                    packagePicker.Items.Add(new ComboBoxItem { Tag = package.Path, Content = package.Path });
                packagePicker.SelectedItem = packagePicker.Items.OfType<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == result.Scope);
            }
            packagePicker.Visibility = result.Packages.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            updatingPicker = false;
        }

        void ShowSummary(ScanCoverageReport result)
        {
            string package = result.Package.Length == 0 ? L("الملفات المفتوحة في المجلد", "Loose files in the folder") : result.Package;
            var rows = result.Resources;
            var visibleKeys = rows.SelectMany(resource => resource.Keys).ToArray();
            int unreadable = rows.Count(row => row.Reason is ScanCoverageReason.Unreadable or ScanCoverageReason.Encrypted);
            int unknown = rows.Count(row => row.Reason is ScanCoverageReason.UnknownFormat or ScanCoverageReason.NestedContainer
                or ScanCoverageReason.NoRecognizedKeys or ScanCoverageReason.Budget);
            int excludedResources = rows.Count(row => row.Reason is ScanCoverageReason.ExplicitExclusion
                or ScanCoverageReason.EngineMetadata or ScanCoverageReason.OtherLocale);
            int duplicateResources = rows.Count(row => row.Reason == ScanCoverageReason.Duplicate);
            string packageCount = result.Packages.Count > 0
                ? Count(L("حزم مرشّحة للفحص", "Package candidates"), result.Packages.Count) + "   "
                : "";
            int selected = visibleKeys.Count(key => key.Reason == ScanCoverageReason.SavedSelection);
            int excluded = visibleKeys.Count(key => key.Reason is ScanCoverageReason.SavedExclusion or ScanCoverageReason.ExplicitExclusion
                or ScanCoverageReason.OtherLocale);
            int undecided = visibleKeys.Count(key => key.Reason == ScanCoverageReason.NoSavedDecision);
            int duplicates = visibleKeys.Count(key => key.Reason == ScanCoverageReason.Duplicate);
            var lines = new List<string>
            {
                packageCount + package + " • " + (result.Mode == ScanCoverageMode.Quick ? L("نظرة سريعة", "Quick inventory") : L("فحص أعمق", "Deeper inspection")),
                Count(L("الموارد المعروضة", "Reported resources"), rows.Count) + "   "
                    + Count(L("فُحصت محتوياتها", "Contents inspected"), rows.Count(row => row.Inspected)) + "   "
                    + Count(L("صيغ معروفة أو مرشّحة", "Known or candidate formats"), rows.Count(row => row.Format != null)),
                Count(L("غير مدعومة", "Unsupported"), rows.Count(row => row.Reason == ScanCoverageReason.Unsupported)) + "   "
                    + Count(L("تعذّرت قراءتها", "Unreadable"), unreadable) + "   " + Count(L("تغطيتها مجهولة", "Coverage unknown"), unknown),
                Count(L("موارد مستبعدة", "Excluded resources"), excludedResources) + "   "
                    + Count(L("موارد فيها تكرار", "Resources with duplicates"), duplicateResources),
                Count(L("المفاتيح المعروضة", "Shown keys"), visibleKeys.Length) + "   " + Count(L("مختارة في الفحص المحفوظ", "Selected in saved scan"), selected)
                    + "   " + Count(L("مستبعدة", "Excluded"), excluded) + "   " + Count(L("مكررة", "Duplicate"), duplicates)
                    + "   " + Count(L("بلا قرار محفوظ", "No saved decision"), undecided)
            };
            if (result.PackageIssue is { } issue)
                lines.Add(L("حالة الحزمة", "Package status") + " • " + CoverageReasonText(issue));
            if (result.UndisplayedResources > 0 || result.SavedKeysLimited || rows.Any(row => row.UndisplayedKeys > 0))
                lines.Add(L("حدود التقرير أخفت بعض الموارد أو المفاتيح.", "Report limits omitted some resources or keys."));
            if (!result.HasSavedScan)
                lines.Add(L("لا يوجد فحص مشروع محفوظ لهذا المصدر والحزمة.", "There is no saved project scan for this source and package."));
            if (result.Mode == ScanCoverageMode.Quick)
                lines.Add(L("تقرأ النظرة السريعة الفهرس ونتائج الفحص المحفوظة.", "Quick inventory reads the index and saved scan results."));
            lines.Add(L("التغطية الكلية للنصوص مجهولة. الاختيار المحفوظ يصف آخر فحص للمشروع.", "Overall text coverage is unknown. Saved selection reflects the last project scan."));
            summary.Text = string.Join(Environment.NewLine, lines);
        }

        void ShowResources()
        {
            resourceRows.Clear();
            if (report != null)
            {
                string query = search.Text.Trim();
                foreach (var resource in report.Resources)
                {
                    string label = resource.Parent == null ? resource.Path : resource.Parent + " / " + resource.Path;
                    if (label.Contains(query, StringComparison.OrdinalIgnoreCase))
                        resourceRows.Add((label + "  •  " + CoverageReasonText(resource.Reason), resource));
                }
            }
            resources.ItemsSource = resourceRows.Select(row => row.Label).ToArray();
            resources.SelectedIndex = resourceRows.Count > 0 ? 0 : -1;
        }

        void ShowResource()
        {
            groups = [];
            if (resources.SelectedIndex >= 0 && resources.SelectedIndex < resourceRows.Count)
            {
                var resource = resourceRows[resources.SelectedIndex].Resource;
                details.Text = string.Join("  •  ", new[] { resource.Format, resource.Language, CoverageReasonText(resource.Reason),
                    Count(L("المفاتيح المعروضة", "Shown keys"), resource.Keys.Count),
                    resource.UndisplayedKeys > 0 ? Count(L("مفاتيح إضافية", "Additional keys"), resource.UndisplayedKeys) : null }
                    .Where(part => !string.IsNullOrEmpty(part)));
                groups.Add((L("كل الجداول واللغات", "All tables and languages"), resource.Keys));
                foreach (var group in resource.Keys.GroupBy(key => (key.Table, key.Language)))
                {
                    string table = group.Key.Table ?? L("الجدول غير محدد", "Unspecified table");
                    string language = group.Key.Language ?? L("اللغة غير محددة", "Unspecified language");
                    groups.Add(($"{table}  •  {language}  ({group.Count():N0})", group));
                }
            }
            else details.Text = "";
            tableAndLanguage.ItemsSource = groups.Select(group => group.Label).ToArray();
            tableAndLanguage.SelectedIndex = groups.Count > 0 ? 0 : -1;
            ShowKeys();
        }

        void ShowKeys() => keys.ItemsSource =
            tableAndLanguage.SelectedIndex >= 0 && tableAndLanguage.SelectedIndex < groups.Count
                ? groups[tableAndLanguage.SelectedIndex].Keys.Select(k => k.Locator + "  •  " + CoverageReasonText(k.Reason)).ToArray()
                : Array.Empty<string>();

        void Place(UIElement element, int row)
        {
            Grid.SetRow(element, row);
            layout.Children.Add(element);
        }

        Button AddButton(string id, string label)
        {
            var button = new Button { Content = label, Margin = new Thickness(0, 0, 6, 4), Padding = new Thickness(8, 4, 8, 4) };
            AutomationProperties.SetAutomationId(button, id);
            toolbar.Children.Add(button);
            return button;
        }

        TextBlock AddText(string id, int row, double? maxHeight = null)
        {
            var text = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 6) };
            AutomationProperties.SetAutomationId(text, id);
            if (maxHeight is { } limit)
            {
                Place(new ScrollViewer
                {
                    MaxHeight = limit,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    Content = text
                }, row);
            }
            else Place(text, row);
            return text;
        }

        ListBox AddList(string id, string name, int row)
        {
            var list = new ListBox { MinHeight = 36 };
            list.SetResourceReference(Control.BackgroundProperty, "BgSurface");
            list.SetResourceReference(Control.ForegroundProperty, "TextPrimary");
            list.SetResourceReference(Control.BorderBrushProperty, "BorderSubtle");
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Auto);
            VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
            AutomationProperties.SetAutomationId(list, id);
            AutomationProperties.SetName(list, name);
            Place(list, row);
            return list;
        }

        static string Count(string label, int value) => $"{label} ({value:N0})";
    }

    private static string CoverageReasonText(ScanCoverageReason reason) => reason switch
    {
        ScanCoverageReason.Indexed => L("موجود في الفهرس", "Indexed"),
        ScanCoverageReason.SavedScan => L("مسجّل في الفحص المحفوظ", "In the saved scan"),
        ScanCoverageReason.Extracted => L("قُرئت مفاتيحه", "Keys extracted"),
        ScanCoverageReason.ExplicitExclusion => L("استُبعد باختيار المشروع", "Excluded by project selection"),
        ScanCoverageReason.EngineMetadata => L("استُبعد بقواعد المحرك", "Excluded by engine rules"),
        ScanCoverageReason.OtherLocale => L("خارج لغة المصدر التي تختارها قاعدة الحزمة", "Outside the package's selected source locales"),
        ScanCoverageReason.NoRecognizedKeys => L("القارئ لم يُرجع مفاتيح", "Reader returned no keys"),
        ScanCoverageReason.Duplicate => L("معرّف مكرر", "Duplicate identifier"),
        ScanCoverageReason.Unsupported => L("القارئ لا يدعم المورد في هذا السياق", "Reader does not support this resource here"),
        ScanCoverageReason.Unreadable => L("تعذّرت القراءة أو التحليل", "Read or parse failed"),
        ScanCoverageReason.UnknownFormat => L("لم تُعرف صيغة نصية مدعومة", "No supported text format recognized"),
        ScanCoverageReason.NestedContainer => L("محتوى الحاوية غير مفحوص", "Container contents uninspected"),
        ScanCoverageReason.Encrypted => L("مورد محمي لم تُقرأ محتوياته", "Protected resource contents unavailable"),
        ScanCoverageReason.Budget => L("تجاوز حد القراءة للتقرير", "Inspection read limit reached"),
        ScanCoverageReason.SavedSelection => L("مختار في الفحص المحفوظ", "Selected in saved scan"),
        ScanCoverageReason.SavedExclusion => L("مستبعد في الفحص المحفوظ", "Excluded in saved scan"),
        _ => L("بلا قرار محفوظ", "No saved decision")
    };
}
