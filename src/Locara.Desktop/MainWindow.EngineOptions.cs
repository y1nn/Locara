using System.IO;
using System.Windows;
using System.Windows.Controls;
using Locara.Core;

namespace Locara.Desktop;

public partial class MainWindow
{
    private bool updatingGettextTarget;
    private bool updatingRtlPluginOption;
    private bool updatingGameMakerShape;
    private bool updatingUnrealDisplay;
    private int unrealDisplayRevision;

    private void ReleaseViewChanged(object sender, RoutedEventArgs e)
    {
        if (ReleaseExportPanel == null) return;
        ReleaseFontPanel.Visibility = ReleaseFont.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ReleaseInstallPanel.Visibility = ReleaseInstall.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ReleaseExportPanel.Visibility = ReleaseExport.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ReleaseScroll.ScrollToTop();
    }

    private async void OpenUnrealTextGroups(object sender, RoutedEventArgs e)
    {
        if (projectPath is not { } path || openingProject || work != null || editorRunLocked) return;
        bool fromEditor = sender == EditorUnrealGroups;
        if (fromEditor && !Rows.IsEnabled) return;
        var ids = fromEditor
            ? Rows.SelectedItems.OfType<Unit>().Select(row => row.Id).ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);

        await Run(async token =>
        {
            var catalog = await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                return UnrealDisplayCatalog.Read(project, token);
            }, token);
            token.ThrowIfCancellationRequested();
            if (!IsLoaded || projectPath != path || openingProject) return;
            var dialog = new UnrealTextGroupsWindow(catalog, ids) { Owner = this };
            if (dialog.ShowDialog() != true || projectPath != path) return;
            token.ThrowIfCancellationRequested();
            var selected = dialog.SelectedIds;
            var mode = dialog.Treatment;
            await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                catalog.Apply(project, selected, mode);
            }, token);
            Notify(L($"حُفظ إعداد العرض لـ {selected.Length:N0} نص. أعد البناء أو حدّث التثبيت لتطبيقه.",
                $"Display settings saved for {selected.Length:N0} lines. Rebuild or update the installation to apply them."), NoticeKind.Success);
        });
    }

    private void ApplyGameMakerSettingsUi(string engine, bool shapeArabic)
    {
        if (GameMakerSettingsBorder == null || GameMakerShapeArabicToggle == null) return;
        bool isGameMaker = engine.Equals("gamemaker", StringComparison.OrdinalIgnoreCase);
        GameMakerSettingsBorder.Visibility = isGameMaker ? Visibility.Visible : Visibility.Collapsed;
        updatingGameMakerShape = true;
        try { GameMakerShapeArabicToggle.IsChecked = shapeArabic; }
        finally { updatingGameMakerShape = false; }
    }

    private void SelectGameMakerShapeArabic(object sender, RoutedEventArgs e)
    {
        if (updatingGameMakerShape || projectPath == null) return;
        bool shape = GameMakerShapeArabicToggle.IsChecked == true;
        try
        {
            using var project = new ProjectStore(projectPath);
            new ProjectSettings(project).GameMakerShapeArabic = shape;
            Notify(shape
                ? StudioStrings.L("سيُشكَّل النص العربي مسبقاً عند بناء data.win — فعّله فقط إذا كان خط اللعبة لا يدعم الربط.", "Pre-shape Arabic when building data files (visual RTL).")
                : StudioStrings.L("سيُحفظ النص العربي منطقياً (UTF-8) في data.win — الوضع الافتراضي الموصى به.", "Save logical Arabic (UTF-8) in data files."));
        }
        catch (Exception error) { Notify(StudioStrings.Error(error), NoticeKind.Error); }
    }

    private void ApplyUnrealSettingsUi(string engine, UnrealArabicDisplayOptions options)
    {
        if (UnrealSettingsBorder == null || UnrealArabicModeSelector == null || UnrealAnchorUiLeftToggle == null || UnrealAutoDetectToggle == null)
            return;
        bool isUnreal = engine.Equals("unreal", StringComparison.OrdinalIgnoreCase);
        UnrealSettingsBorder.Visibility = isUnreal ? Visibility.Visible : Visibility.Collapsed;
        updatingUnrealDisplay = true;
        try
        {
            UnrealArabicModeSelector.SelectedItem = UnrealArabicModeSelector.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(i => string.Equals(i.Tag?.ToString(), options.Mode, StringComparison.OrdinalIgnoreCase))
                ?? UnrealArabicModeSelector.Items.OfType<ComboBoxItem>().FirstOrDefault();
            UnrealAnchorUiLeftToggle.IsChecked = options.AnchorUiLeft;
            UnrealAutoDetectToggle.IsChecked = options.AutoDetect;
            UnrealAutoDetectToggle.IsEnabled = isUnreal && options.Mode == UnrealArabicDisplayOptions.ModeSubtitles;
        }
        finally { updatingUnrealDisplay = false; }
    }

    private void SelectUnrealArabicSettings(object sender, RoutedEventArgs e)
    {
        if (updatingUnrealDisplay || projectPath == null || UnrealArabicModeSelector == null
            || UnrealAnchorUiLeftToggle == null || UnrealAutoDetectToggle == null)
            return;
        string mode = (UnrealArabicModeSelector.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? UnrealArabicDisplayOptions.ModeLogical;
        var opts = UnrealArabicDisplayOptions.Parse(mode, UnrealAnchorUiLeftToggle.IsChecked == true)
            with { AutoDetect = UnrealAutoDetectToggle.IsChecked == true };
        UnrealAutoDetectToggle.IsEnabled = opts.Mode == UnrealArabicDisplayOptions.ModeSubtitles;
        try
        {
            using var project = new ProjectStore(projectPath);
            new ProjectSettings(project).SaveUnrealDisplayOptions(opts);
            unrealDisplayRevision++;
            Notify(StudioStrings.L(
                "تم حفظ إعدادات العرض العربي لمحرك Unreal — ستُطبّق عند بناء الحزمة أو التثبيت.",
                "Saved Unreal Engine Arabic display settings. They will apply on the next build or install."),
                NoticeKind.Success);
        }
        catch (Exception error)
        {
            if (sender == UnrealAutoDetectToggle)
            {
                updatingUnrealDisplay = true;
                try { UnrealAutoDetectToggle.IsChecked = !opts.AutoDetect; }
                finally { updatingUnrealDisplay = false; }
            }
            Notify(StudioStrings.Error(error), NoticeKind.Error);
        }
    }

    private void ApplyUnityRtlPluginUi(bool isUnity, string destination, UnityRtlPluginInspection? inspection, bool includeInPackage)
    {
        if (UnityClassicRtlPluginBorder == null) return;
        if (!isUnity || inspection == null || inspection.Status == UnityRtlPluginStatus.NotUnity)
        {
            UnityClassicRtlPluginBorder.Visibility = Visibility.Collapsed;
            return;
        }

        UnityClassicRtlPluginBorder.Visibility = Visibility.Visible;
        updatingRtlPluginOption = true;
        try
        {
            IncludeClassicRtlPluginToggle.IsChecked = includeInPackage;
            IncludeClassicRtlPluginToggle.IsEnabled = inspection.Status != UnityRtlPluginStatus.UnsupportedIl2Cpp;
        }
        finally { updatingRtlPluginOption = false; }

        var (summary, guidance) = inspection.Status switch
        {
            UnityRtlPluginStatus.UnsupportedIl2Cpp => ("IL2CPP · unsupported", "The classic wrapping plugin requires a Unity Mono game."),
            UnityRtlPluginStatus.BepInExMissing => ("BepInEx 5 missing", "Install BepInEx 5 in the game folder to activate the plugin."),
            UnityRtlPluginStatus.InstalledStandalone => ("Standalone plugin installed", "Remove the standalone plugin here to restore its original files."),
            UnityRtlPluginStatus.InstalledWithPackage => ("Included in the translation", "Restore the installed translation to remove the bundled plugin."),
            UnityRtlPluginStatus.ModifiedExternally => ("Plugin files changed", "Review external changes and the backup before reinstalling."),
            UnityRtlPluginStatus.RecoveryRequired => ("Recovery required", "Check the installation receipt and restore originals before retrying."),
            _ => ("Ready to install", "The plugin corrects line wrapping in classic Unity text controls.")
        };
        UnityRtlPluginStatusBadge.Text = English ? $"{inspection.Backend} · {summary}" : inspection.Summary;
        string badgeKey = inspection.Status switch
        {
            UnityRtlPluginStatus.InstalledStandalone or UnityRtlPluginStatus.InstalledWithPackage or UnityRtlPluginStatus.ReadyToInstall => "SuccessFg",
            UnityRtlPluginStatus.BepInExMissing or UnityRtlPluginStatus.ModifiedExternally or UnityRtlPluginStatus.RecoveryRequired => "WarningFg",
            _ => "TextMuted"
        };
        UnityRtlPluginStatusBadge.SetResourceReference(TextBlock.ForegroundProperty, badgeKey);
        UnityRtlPluginDetailText.Text = !English ? inspection.Guidance : guidance
            + (inspection.HasBepInEx ? " BepInEx 5 detected." : "");

        bool canInstall = !string.IsNullOrWhiteSpace(destination)
            && inspection.Status is UnityRtlPluginStatus.ReadyToInstall or UnityRtlPluginStatus.BepInExMissing or UnityRtlPluginStatus.ModifiedExternally;
        InstallUnityRtlPluginBtn.Visibility = canInstall ? Visibility.Visible : Visibility.Collapsed;
        InstallUnityRtlPluginBtn.Content = inspection.Status == UnityRtlPluginStatus.ModifiedExternally
            ? StudioStrings.L("إعادة تثبيت ملحق الالتفاف", "Reinstall wrapping plugin")
            : StudioStrings.L("تثبيت ملحق الالتفاف الآن (مع نسخة احتياطية)", "Install reflow plugin with backup");

        RemoveUnityRtlPluginBtn.Visibility = inspection.Status is UnityRtlPluginStatus.InstalledStandalone or UnityRtlPluginStatus.ModifiedExternally
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void SelectClassicRtlPluginOption(object sender, RoutedEventArgs e)
    {
        if (updatingRtlPluginOption || projectPath == null) return;
        bool include = IncludeClassicRtlPluginToggle.IsChecked == true;
        try
        {
            using var project = new ProjectStore(projectPath);
            new ProjectSettings(project).IncludeClassicUnityRtlPlugin = include;
            Notify(include
                ? StudioStrings.L("سيُرفق ملحق إصلاح التفاف الأسطر (Locara.UnityRtlFix) تلقائياً عند بناء أو تثبيت حزمة التعريب.", "Include the Locara line wrapping plugin with builds.")
                : StudioStrings.L("أُلغي الإرفاق التلقائي لملحق الالتفاف مع حزم البناء.", "Automatic inclusion of the wrapping plugin is off."), NoticeKind.Cancelled);
        }
        catch (Exception error) { Notify(StudioStrings.Error(error), NoticeKind.Error); }
    }

    private async void InstallUnityRtlPluginClick(object sender, RoutedEventArgs e)
    {
        if (projectPath is not { } path || work != null || !SaveEdits()) return;
        if (MessageBox.Show(this, L("تثبيت ملحق الالتفاف في مجلد اللعبة مع نسخة احتياطية؟", "Install the line wrap plugin in the game folder with a backup?") + "\n" + SourcePath.Text,
            "Locara", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        await Run(async ct =>
        {
            var (installed, inspection) = await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                var res = UnityClassicRtlPlugin.InstallStandalone(project, ct);
                return (res, UnityClassicRtlPlugin.Inspect(project, ct));
            }, ct);
            SetBuildDetails(() => (StudioStrings.English ? $"Installed wrapping plugin ({installed.Files} files) with SHA-256 backup\n" : $"ثُبّت ملحق إصلاح الالتفاف ({installed.Files} ملفات) مع نسخة احتياطية SHA-256:\n") +
                $"• {UnityClassicRtlPlugin.PluginRelativePath}\n• {UnityClassicRtlPlugin.ConfigRelativePath}");
            Notify(inspection.HasBepInEx
                ? StudioStrings.L("✓ ثُبّت ملحق إصلاح الالتفاف بنجاح (BepInEx 5 مكتشف وجاهز).", "Wrapping plugin installed. BepInEx 5 detected and ready.")
                : StudioStrings.L("ثُبّتت ملفات الملحق داخل BepInEx/plugins — تذكّر فك ضغط BepInEx 5 في مجلد اللعبة لتفعيله.", "Plugin files installed in BepInEx/plugins. Extract BepInEx 5 into the game folder to activate."));
            RefreshDirectInstallStatus();
        });
    }

    private async void RemoveUnityRtlPluginClick(object sender, RoutedEventArgs e)
    {
        if (projectPath is not { } path || work != null || !SaveEdits()) return;
        if (MessageBox.Show(this, L("إزالة الملحق واستعادة الملفات الأصلية؟", "Remove the plugin and restore the original files?") + "\n" + SourcePath.Text,
            "Locara", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        await Run(async ct =>
        {
            int restored = await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                return UnityClassicRtlPlugin.UninstallStandalone(project, ct);
            }, ct);
            SetBuildDetails(() => (StudioStrings.English ? $"Removed plugin and restored {restored} original files." : $"أُزيل ملحق إصلاح الالتفاف واستُعيدت الحالة الأصلية ({restored} ملفات)."));
            Notify(StudioStrings.L("أُزيل ملحق إصلاح الالتفاف واستُعيدت الملفات الأصلية.", "Removed wrapping plugin and restored original files."), NoticeKind.Success);
            RefreshDirectInstallStatus();
        });
    }

    private void PopulateGettextPoTargetSelector(bool hasActivePot, List<string> siblingPos, string savedTarget)
    {
        if (GettextPoTargetBorder == null || GettextPoTargetSelector == null) return;
        if (!hasActivePot)
        {
            GettextPoTargetBorder.Visibility = Visibility.Collapsed;
            return;
        }
        GettextPoTargetBorder.Visibility = Visibility.Visible;
        updatingGettextTarget = true;
        try
        {
            GettextPoTargetSelector.Items.Clear();
            foreach (string poPath in siblingPos)
            {
                string fileName = Path.GetFileName(poPath);
                GettextPoTargetSelector.Items.Add(new ComboBoxItem
                {
                    Tag = poPath,
                    Content = (StudioStrings.English ? $"Replace an installed language file (recommended) · {fileName}" : $"استبدال ملف لغة مثبّت داخل اللعبة (موصى به): {fileName}")
                });
            }
            GettextPoTargetSelector.Items.Add(new ComboBoxItem
            {
                Tag = "export-ar",
                Content = StudioStrings.L("تعديل القالب (.pot) + تصدير ملف عربي مستقل (*_ar.po)", "Edit template (.pot) and export a separate Arabic file (*_ar.po)")
            });
            GettextPoTargetSelector.Items.Add(new ComboBoxItem
            {
                Tag = "pot-only",
                Content = StudioStrings.L("تعديل ملف القالب (.pot) فقط", "Edit template (.pot) only")
            });

            string effective = string.IsNullOrWhiteSpace(savedTarget) ? "export-ar" : savedTarget;
            ComboBoxItem? match = null;
            foreach (var obj in GettextPoTargetSelector.Items)
            {
                if (obj is ComboBoxItem item
                    && string.Equals(item.Tag as string, effective, StringComparison.OrdinalIgnoreCase))
                {
                    match = item;
                    break;
                }
            }
            GettextPoTargetSelector.SelectedItem = match ?? GettextPoTargetSelector.Items[0];
        }
        finally { updatingGettextTarget = false; }
    }

    private void SelectGettextPoTarget(object sender, SelectionChangedEventArgs e)
    {
        if (updatingGettextTarget || projectPath == null) return;
        if (GettextPoTargetSelector.SelectedItem is not ComboBoxItem item) return;
        string target = (item.Tag as string) ?? "";
        try
        {
            using var project = new ProjectStore(projectPath);
            new ProjectSettings(project).GettextPoTarget = target;
            Notify(target is "export-ar" or "pot-only"
                ? StudioStrings.L("تم حفظ خيار تصدير Gettext للمشروع.", "Saved Gettext export settings.")
                : (StudioStrings.English ? $"Trials and builds will apply the translation to {Path.GetFileName(target)}." : $"سيُطبّق التعريب على «{Path.GetFileName(target)}» عند التجربة والتثبيت (مع نسخة احتياطية كاملة)."));
        }
        catch (Exception error)
        {
            Notify(StudioStrings.Error(error), NoticeKind.Error);
        }
    }
}
