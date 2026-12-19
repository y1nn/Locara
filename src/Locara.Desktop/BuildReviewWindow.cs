using System.Windows;
using System.Windows.Controls;
using Locara.Core;
using static Locara.Desktop.MainWindow;

namespace Locara.Desktop;

internal sealed class BuildReviewWindow : Window
{
    internal BuildReviewWindow(PackagePreview plan, bool automaticOutput, string? trialDestination = null,
        GameLaunch launch = GameLaunch.None)
    {
        Title = launch switch
        {
            GameLaunch.Steam => L("تجربة اللعبة عبر Steam", "Steam trial"),
            GameLaunch.GodotPack => L("تجربة لعبة Godot", "Godot trial"),
            GameLaunch.RenpyCopy => L("تجربة لعبة Ren’Py", "Ren’Py trial"),
            _ => plan.Final ? L("مراجعة الحزمة النهائية", "Review final package") : L("مراجعة حزمة التجربة", "Review preview package")
        };
        Width = 740;
        Height = 480;
        MinWidth = 500;
        MinHeight = 320;
        FlowDirection = English ? FlowDirection.LeftToRight : FlowDirection.RightToLeft;
        UseLayoutRounding = true;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ThemeManager.AttachWindow(this);

        var layout = DialogLayout.Create(Title, L("راجع الملفات التي ستتغيّر ووجهة الحزمة قبل المتابعة.", "Check the destination and changed files before continuing."));
        var buttons = DialogLayout.AddFooter(layout);
        var build = new Button
        {
            Content = trialDestination != null ? L("تشغيل التجربة الآن", "Start trial") : automaticOutput ? L("بناء الحزمة", "Build package") : L("اختيار مجلد المخرجات", "Choose output folder"),
            IsDefault = trialDestination == null
        };
        build.SetResourceReference(StyleProperty, "PrimaryButtonStyle");
        build.Click += (_, _) => DialogResult = true;
        buttons.Children.Add(build);
        var cancel = DialogLayout.CancelButton();
        if (English) cancel.Content = "Cancel";
        buttons.Children.Add(cancel);

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        var summary = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        var counts = new TextBlock { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.Medium };
        DialogLayout.SetMetrics(counts,
            (L("نصوص مؤهلة للبناء", "Eligible translations"), plan.Resources.Sum(resource => resource.Translations).ToString("N0")),
            (L("ملفات ستتغيّر", "Files to change"), plan.ChangedFiles.Count.ToString("N0")));
        summary.Children.Add(counts);

        void AddDetail(string value, bool path = false)
        {
            if (value.Length == 0) return;
            var detail = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
            if (path) detail.SetResourceReference(StyleProperty, "TabularMonoTextStyle");
            detail.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            summary.Children.Add(detail);
        }

        AddDetail(plan.Package, path: true);
        AddDetail(StudioStrings.Diagnostic(plan.Notice));
        if (launch == GameLaunch.Steam)
            AddDetail(L("ستُطبّق الحزمة مؤقتاً على تثبيت Steam التالي، ويستعيد Locara الأصل تلقائياً بعد إغلاق اللعبة:", "Temporarily apply to this Steam installation and restore originals when the game closes."));
        else if (trialDestination != null)
            AddDetail(L("ستُشغّل التجربة من المسار المستقل التالي:", "Launch the trial from this separate path."));
        if (trialDestination != null) AddDetail(trialDestination, path: true);
        if (plan.SkippedUnroutableFiles.Count > 0 || plan.Blocked > 0)
        {
            var exclusions = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
            var metrics = new List<(string, string)>();
            if (plan.SkippedUnroutableFiles.Count > 0)
                metrics.Add((L("ملفات مستثناة لحماية الأصل (بلا مسار في فتحة اللغة)", "Missing destination slot · files excluded"), plan.SkippedUnroutableFiles.Count.ToString("N0")));
            if (plan.Blocked > 0)
                metrics.Add((L("نصوص مستبعدة من البناء", "Excluded lines"), plan.Blocked.ToString("N0")));
            DialogLayout.SetMetrics(exclusions, metrics.ToArray());
            exclusions.SetResourceReference(TextBlock.ForegroundProperty, "WarningFg");
            summary.Children.Add(exclusions);
        }
        body.Children.Add(new ScrollViewer { Content = summary, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var filesList = new ListBox { FlowDirection = FlowDirection.LeftToRight, ItemsSource = plan.ChangedFiles };
        filesList.SetResourceReference(FontFamilyProperty, "MonoFont");
        Grid.SetColumn(filesList, 1);
        body.Children.Add(filesList);
        layout.Children.Add(body);
        Content = layout;
    }
}
