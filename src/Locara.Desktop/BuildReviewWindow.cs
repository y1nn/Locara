using System.Windows;
using System.Windows.Controls;
using Locara.Core;

namespace Locara.Desktop;

internal sealed class BuildReviewWindow : Window
{
    internal BuildReviewWindow(PackagePreview plan, bool automaticOutput, string? trialDestination = null,
        GameLaunch launch = GameLaunch.None)
    {
        Title = launch switch
        {
            GameLaunch.Steam => "تجربة اللعبة عبر Steam",
            GameLaunch.GodotPack => "تجربة لعبة Godot",
            GameLaunch.RenpyCopy => "تجربة لعبة Ren’Py",
            _ => plan.Final ? "مراجعة الحزمة النهائية" : "مراجعة حزمة التجربة"
        };
        Width = 740;
        Height = 480;
        MinWidth = 500;
        MinHeight = 320;
        FlowDirection = FlowDirection.RightToLeft;
        UseLayoutRounding = true;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ThemeManager.AttachWindow(this);

        var layout = DialogLayout.Create(Title, "راجع الملفات التي ستتغيّر ووجهة الحزمة قبل المتابعة.");
        var buttons = DialogLayout.AddFooter(layout);
        var build = new Button
        {
            Content = trialDestination != null ? "تشغيل التجربة الآن" : automaticOutput ? "بناء الحزمة" : "اختيار مجلد المخرجات",
            IsDefault = trialDestination == null
        };
        build.SetResourceReference(StyleProperty, "PrimaryButtonStyle");
        build.Click += (_, _) => DialogResult = true;
        buttons.Children.Add(build);
        buttons.Children.Add(DialogLayout.CancelButton());

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        var summary = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        var counts = new TextBlock { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.Medium };
        DialogLayout.SetMetrics(counts,
            ("نصوص مؤهلة للبناء", plan.Resources.Sum(resource => resource.Translations).ToString("N0")),
            ("ملفات ستتغيّر", plan.ChangedFiles.Count.ToString("N0")));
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
        AddDetail(plan.Notice);
        if (launch == GameLaunch.Steam)
            AddDetail("ستُطبّق الحزمة مؤقتاً على تثبيت Steam التالي، ويستعيد Locara الأصل تلقائياً بعد إغلاق اللعبة:");
        else if (trialDestination != null)
            AddDetail("ستُشغّل التجربة من المسار المستقل التالي:");
        if (trialDestination != null) AddDetail(trialDestination, path: true);
        if (plan.SkippedUnroutableFiles.Count > 0 || plan.Blocked > 0)
        {
            var exclusions = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
            var metrics = new List<(string, string)>();
            if (plan.SkippedUnroutableFiles.Count > 0)
                metrics.Add(("ملفات مستثناة لحماية الأصل (بلا مسار في فتحة اللغة)", plan.SkippedUnroutableFiles.Count.ToString("N0")));
            if (plan.Blocked > 0)
                metrics.Add(("نصوص مستبعدة من البناء", plan.Blocked.ToString("N0")));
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
