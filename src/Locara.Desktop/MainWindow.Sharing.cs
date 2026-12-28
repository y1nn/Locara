using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Locara.Core;

namespace Locara.Desktop;

public partial class MainWindow
{
    private const string ShareFolderKey = "player-share-folder";

    private async void SharePlayerClick(object sender, RoutedEventArgs e)
    {
        if (projectPath is not { } path || work != null || !SaveEdits() || !TrySyncSourceAdvancedSettings(path)) return;
        if (!await ConfirmCompatibility(path)) return;
        if (!await EnsureOriginalsBeforeActionAsync(L("إنشاء تعريب للمشاركة", "creating a player package"))) return;
        string password = ZipPassword.Password;
        await Run(async ct =>
        {
            var choices = await Task.Run(() =>
            {
                using var store = ProjectStore.OpenReadOnly(path);
                return new ProjectService(store).ResolveTargetLanguageSlot(password, ct);
            }, ct);
            var picker = new PlayerLanguageWindow(choices) { Owner = this };
            if (picker.ShowDialog() != true) throw new DialogDeclinedException();
            string[] locales = picker.Locales;
            Notify(L("جارٍ فحص ملفات اللغات المحددة…", "Checking the selected language files…"), NoticeKind.Progress);
            var data = await Task.Run(() =>
            {
                using var store = ProjectStore.OpenReadOnly(path);
                var service = new ProjectService(store);
                var plans = locales.Select(code => service.PreviewPlayerLanguage(code, password, ct)).ToArray();
                return (plans, store.Info.Name, counts: store.ReviewCounts(), folder: store.Get(ShareFolderKey));
            }, ct);
            if (data.plans.Any(plan => plan.ChangedFiles.Count == 0 || !plan.Resources.Any(r => r.Translations > 0)))
            {
                Notify(L("لا توجد ملفات مترجمة مناسبة لإحدى اللغات. اختر لغة أخرى أو راجع النصوص المعتمدة.",
                    "A selected language has no eligible changes. Choose another or review approved texts."), NoticeKind.Warning);
                return;
            }
            var dialog = new PlayerShareWindow(data.Name, data.plans, data.counts, data.folder) { Owner = this };
            if (dialog.ShowDialog() != true) throw new DialogDeclinedException();
            var (folder, game, translator) = dialog.Selection;
            Notify(L("جارٍ بناء التعريب والتحقق من الملفات…", "Building and checking the player package…"), NoticeKind.Progress);
            try
            {
                string file = await Task.Run(() =>
                {
                    static Stream Asset(string name) => typeof(MainWindow).Assembly.GetManifestResourceStream("Locara." + name)
                        ?? throw new NotSupportedException("Use the packaged Windows release.");
                    using var setup = Asset("PlayerSetup");
                    using var license = Asset("License");
                    using var notices = Asset("Notices");
                    using var store = new ProjectStore(path);
                    string output = new ProjectService(store).CreatePlayerPackage(folder, game, translator,
                        new(setup, license, notices), data.plans, password, ct);
                    store.Set(ShareFolderKey, folder);
                    return output;
                }, ct);
                ShowExportResult(file, L("أرسل ملف ZIP كاملًا للاعب. بعد فك الضغط يشغّل Arabic-Setup.exe.",
                    "Send the entire ZIP to the player. Extract it and run Arabic-Setup.exe."));
            }
            catch (AmbiguousPlayerOptionsException)
            {
                string hint = L("خياران للغة يُغيّران الملفات نفسها بالمحتوى نفسه. اختر لغة واحدة منهما وأعد إنشاء الحزمة.",
                    "Two language choices produce identical changes. Keep just one of them and rebuild the package.");
                Notify(hint, NoticeKind.Warning);
                MessageBox.Show(this, hint, dialog.Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (NotSupportedException)
            {
                string hint = L("تعذّر إنشاء مثبّت مستقل لهذه الموارد أو لهذا الإصدار. استخدم بناء حزمة نهائية ضمن الخيارات المتقدمة.",
                    "Standalone setup is unavailable for these resources or this build. Use Build approved package under Advanced options.");
                Notify(hint, NoticeKind.Warning);
                MessageBox.Show(this, hint, dialog.Title, MessageBoxButton.OK, MessageBoxImage.Information);
            }
        });
    }

    private void OpenShareFolder(object sender, RoutedEventArgs e)
    {
        if (projectPath == null) return;
        try
        {
            using var store = ProjectStore.OpenReadOnly(projectPath);
            OpenExportDirectory(store.Get(ShareFolderKey));
        }
        catch (Exception ex) { Notify(StudioStrings.Error(ex), NoticeKind.Error); }
    }

    private void OpenExportDirectory(string folder)
    {
        if (!Path.IsPathFullyQualified(folder) || folder.StartsWith(@"\\", StringComparison.Ordinal) || !Directory.Exists(folder))
        {
            Notify(L("أنشئ تعريبًا أولًا أو تحقق من وجود مجلد التصدير.", "Create a player package first or check the export folder."), NoticeKind.Warning);
            return;
        }
        Process.Start(new ProcessStartInfo(Path.GetFullPath(folder)) { UseShellExecute = true });
    }

    private void ShowExportResult(string file, string result)
    {
        Notify(result, NoticeKind.Success);
        var window = new Window
        {
            Title = L("اكتمل التصدير", "Export complete"), Owner = this, Width = 540, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, FlowDirection = FlowDirection
        };
        ThemeManager.AttachWindow(window);
        var layout = DialogLayout.Create(window.Title, result);
        var footer = DialogLayout.AddFooter(layout);
        var open = new Button { Content = L("فتح مكان الملف", "Open file location") };
        open.SetResourceReference(StyleProperty, "PrimaryButtonStyle");
        open.Click += (_, _) => window.DialogResult = true;
        footer.Children.Add(open);
        footer.Children.Add(new Button { Content = L("إغلاق", "Close"), IsCancel = true, Margin = new Thickness(8, 0, 0, 0) });
        layout.Children.Add(new TextBox { Text = file, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FlowDirection = FlowDirection.LeftToRight });
        window.Content = layout;
        if (window.ShowDialog() == true) OpenExportDirectory(Path.GetDirectoryName(file)!);
    }
}
