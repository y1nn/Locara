using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Locara.Core;
using Microsoft.Win32;
using static Locara.Desktop.MainWindow;

namespace Locara.Desktop;

internal sealed class PlayerLanguageWindow : Window
{
    internal string[] Locales { get; private set; } = [];

    internal static string NameFor(string code)
    {
        if (code.Length == 0) return L("اللغة الأصلية (الإنجليزية عادةً)", "Original language (usually English)");
        if (!English) return TargetLanguageSlotService.FormatSlotDisplayLabel(code);
        try { return System.Globalization.CultureInfo.GetCultureInfo(code.Replace('_', '-')).EnglishName + " (" + code + ")"; }
        catch (System.Globalization.CultureNotFoundException) { return code; }
    }

    internal PlayerLanguageWindow(TargetLanguageSlotResolution choices)
    {
        Title = L("أي لغة يحلّ محلها التعريب؟", "Which language should Arabic replace?");
        Width = 560;
        Height = 510;
        MinHeight = 370;
        MinWidth = 390;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FlowDirection = English ? FlowDirection.LeftToRight : FlowDirection.RightToLeft;
        ThemeManager.AttachWindow(this);
        var layout = DialogLayout.Create(Title, L("حدّد لغة واحدة أو أكثر. يختار اللاعب إحداها عند التثبيت ثم يختارها داخل اللعبة. كل لغة إضافية تزيد حجم الملف ووقت البناء. إعدادات مشروعك لن تتغيّر.",
            "Choose one or more languages. Players select one in Setup and then in the game. Extra languages increase package size and build time. Project settings stay unchanged."));
        var footer = DialogLayout.AddFooter(layout);
        var next = new Button { Content = L("متابعة", "Continue"), IsDefault = true };
        next.SetResourceReference(StyleProperty, "PrimaryButtonStyle");
        footer.Children.Add(next);
        footer.Children.Add(DialogLayout.CancelButton());
        var list = new StackPanel();
        if (choices.AvailableSlots.Count == 1)
            list.Children.Add(new TextBlock
            {
                Text = L("لم يجد Locara ملفات لغة أخرى مطابقة في المصدر المفحوص.",
                    "Locara found no matching files for other languages in the scanned source."),
                TextWrapping = TextWrapping.Wrap
            });
        var boxes = new List<CheckBox>();
        if (choices.SavedSlotUnavailable)
            list.Children.Add(new TextBlock { Text = L("اللغة المحفوظة غير متاحة. اختر بديلًا.", "Saved language unavailable. Please choose another."), TextWrapping = TextWrapping.Wrap });
        foreach (var slot in choices.AvailableSlots.OrderByDescending(x => x == choices.EffectiveSlot))
        {
            string label = NameFor(slot.LocaleCode);
            if (!slot.IsDefault && slot.TotalActiveResourceCount > 0)
                label += L($"  ·  {slot.MatchedResourceCount} من {slot.TotalActiveResourceCount} ملفات", $"  ·  {slot.MatchedResourceCount} of {slot.TotalActiveResourceCount} files");
            var box = new CheckBox { Content = label, Tag = slot.LocaleCode, Margin = new Thickness(4, 8, 4, 8),
                IsChecked = !choices.SavedSlotUnavailable && slot == choices.EffectiveSlot };
            box.Checked += (_, _) => Update();
            box.Unchecked += (_, _) => Update();
            boxes.Add(box);
            list.Children.Add(box);
        }
        void Update()
        {
            Locales = boxes.Where(b => b.IsChecked == true).Select(b => (string)b.Tag).ToArray();
            next.IsEnabled = Locales.Length is > 0 and <= 64;
        }
        Update();
        next.Click += (_, _) => DialogResult = true;
        layout.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = layout;
    }
}

internal sealed class PlayerShareWindow : Window
{
    internal (string Folder, string Game, string Translator) Selection { get; private set; }

    internal PlayerShareWindow(string name, IReadOnlyList<PackagePreview> plans, IReadOnlyDictionary<string, int> counts, string folder)
    {
        Title = L("إنشاء تعريب جاهز للمشاركة", "Create player package");
        Width = 640;
        Height = 635;
        MinHeight = 400;
        MinWidth = 460;
        FlowDirection = English ? FlowDirection.LeftToRight : FlowDirection.RightToLeft;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ThemeManager.AttachWindow(this);
        var layout = DialogLayout.Create(Title, L("ملف ZIP واحد مع مثبّت مستقل لويندوز 64 بت. ستظهر الأسماء التي تكتبها للاعب.",
            "One ZIP with an offline Windows x64 installer. Players will see the names you enter."));
        var footer = DialogLayout.AddFooter(layout);
        var create = new Button { Content = L("إنشاء التعريب", "Create package") };
        create.SetResourceReference(StyleProperty, "PrimaryButtonStyle");
        footer.Children.Add(create);
        footer.Children.Add(DialogLayout.CancelButton());
        var body = new StackPanel();
        layout.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var metrics = new TextBlock { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold };
        DialogLayout.SetMetrics(metrics, (L("المعتمد", "Approved"), counts["approved"].ToString("N0")),
            (L("التغطية", "Coverage"), ((double)counts["approved"] / Math.Max(1, counts["total"])).ToString("P1")));
        body.Children.Add(metrics);
        TextBlock Note(string text)
        {
            var label = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 4) };
            body.Children.Add(label);
            return label;
        }
        foreach (var option in plans)
        {
            string language = PlayerLanguageWindow.NameFor(option.PlayerLocale!);
            int eligible = option.Resources.Sum(r => r.Translations);
            Note(L($"لغة الاستبدال — {language} · {eligible:N0} نص", $"Replace {language} · {eligible:N0} texts"));
        }
        var gameLabel = Note(L("اسم اللعبة", "Game name"));
        var game = new TextBox { Text = name, MaxLength = 96 };
        AutomationProperties.SetLabeledBy(game, gameLabel);
        body.Children.Add(game);
        var authorLabel = Note(L("اسم المترجم (اختياري)", "Translator name (optional)"));
        var author = new TextBox { MaxLength = 96 };
        AutomationProperties.SetLabeledBy(author, authorLabel);
        body.Children.Add(author);
        var locationLabel = Note(L("مكان الحفظ", "Save location"));
        if (!Directory.Exists(folder)) folder = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var choose = new Button { Content = L("تغيير المجلد", "Change folder"), HorizontalAlignment = HorizontalAlignment.Left };
        var location = new TextBox { IsReadOnly = true, FlowDirection = FlowDirection.LeftToRight, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6) };
        AutomationProperties.SetLabeledBy(location, locationLabel);
        body.Children.Add(location);
        body.Children.Add(choose);
        var warning = Note("");
        warning.SetResourceReference(ForegroundProperty, "TextSecondary");
        foreach (var option in plans)
        {
            string language = PlayerLanguageWindow.NameFor(option.PlayerLocale!);
            body.Children.Add(new Expander
            {
                Header = L($"الملفات المتغيّرة ({option.ChangedFiles.Count}) · {language}", $"Changed files ({option.ChangedFiles.Count}) · {language}"),
                Content = new TextBlock { Text = string.Join('\n', option.ChangedFiles), TextWrapping = TextWrapping.Wrap, FlowDirection = FlowDirection.LeftToRight }
            });
            foreach (string notice in option.Notice.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                if (notice.StartsWith("تم حقن التعريب في فتحة لغة «", StringComparison.Ordinal))
                    Note(L($"لعرض العربية بعد التثبيت، اختر «{language}» في إعدادات اللعبة.",
                        $"After installation, select {language} in the game to display Arabic."));
                else Note(StudioStrings.Diagnostic(notice));
            }
            if (option.Blocked > 0 || option.SkippedUnroutableFiles.Count > 0)
                Note(L($"نصوص مستبعدة {option.Blocked} · ملفات بلا مسار {option.SkippedUnroutableFiles.Count}",
                    $"Excluded lines {option.Blocked} · Unroutable files {option.SkippedUnroutableFiles.Count}"));
        }
        var containers = plans.SelectMany(x => x.ChangedFiles)
            .Where(file => Path.GetExtension(file).ToLowerInvariant() is ".pak" or ".pck" or ".assets" or ".bundle" or ".win" or ".zip" or ".ucas")
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (containers.Length > 0)
        {
            var alert = Note(L($"تضم الحزمة ملفات مجمّعة ({containers.Length}). قد تتضمن موارد لم تتغير. راجع محتوياتها قبل المشاركة.",
                $"The package includes {containers.Length} container file(s). They may contain unchanged assets. Check their contents before sharing."));
            alert.SetResourceReference(ForegroundProperty, "WarningFg");
        }
        Note(L("قد تشمل الحزمة أرشيفًا كاملًا معدّلًا أو خطوطًا أو موارد أصلية. راجع الملفات وتأكد من حقك في توزيعها.",
            "A changed file can include a full archive, fonts or original assets. Check that you can redistribute them."));
        var consent = new CheckBox { Content = L("لدي إذن بمشاركة الملفات المدرجة", "I have permission to share the included files") };
        body.Children.Add(consent);

        void Update()
        {
            string title = game.Text.Trim(), translator = author.Text.Trim();
            bool valid = PlayerPackage.ValidLabel(title) && PlayerPackage.ValidLabel(translator, optional: true);
            string output = valid ? Path.Combine(folder, title + "-Arabic.zip") : "";
            location.Text = valid ? output : folder;
            warning.Text = !valid ? L("تحقق من الأسماء واحذف رموز المسارات.", "Check names and remove path characters.")
                : File.Exists(output) ? L("الملف موجود. غيّر الاسم أو المجلد.", "File already exists. Change the name or folder.") : "";
            create.IsEnabled = consent.IsChecked == true && warning.Text.Length == 0 && Directory.Exists(folder);
            Selection = (folder, title, translator);
        }
        choose.Click += (_, _) =>
        {
            var picker = new OpenFolderDialog { Title = L("مجلد التصدير", "Export folder"), InitialDirectory = folder };
            if (picker.ShowDialog(this) != true) return;
            folder = picker.FolderName;
            Update();
        };
        game.TextChanged += (_, _) => Update();
        author.TextChanged += (_, _) => Update();
        consent.Checked += (_, _) => Update();
        consent.Unchecked += (_, _) => Update();
        create.Click += (_, _) => DialogResult = true;
        Content = layout;
        Update();
    }
}
