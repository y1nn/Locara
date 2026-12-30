using System.IO;
using System.Windows;
using System.Windows.Controls;
using Locara.Core;

namespace Locara.Desktop;

public partial class MainWindow
{
    private IReadOnlyList<string> orphanedLocaraPatches = [];
    private int directInstallRefreshRequest;

    private void OpenRecoveryFolder(object sender, RoutedEventArgs e)
    {
        if (RecoveryFolder.Tag is not string directory || !Directory.Exists(directory)) return;
        try
        {
            for (var folder = new DirectoryInfo(directory); folder != null; folder = folder.Parent)
                if (folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException(L("مجلد الاستعادة يحتوي على رابط.", "Recovery path contains a link."));
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(directory) { UseShellExecute = true });
        }
        catch (Exception error) { Notify(StudioStrings.Error(error), NoticeKind.Error); }
    }

    private void RetryInstallInspection(object sender, RoutedEventArgs e)
    {
        ClearCompatibility();
        RefreshDirectInstallStatus();
    }

    private async void RefreshDirectInstallStatus()
    {
        int request = ++directInstallRefreshRequest;
        TargetLanguageSlotSelector.IsEnabled = false;
        if (projectPath == null) ClearCompatibility();
        int displayRevision = unrealDisplayRevision;
        RecoveryFolder.Visibility = Visibility.Collapsed;
        RecoveryFolder.Tag = null;
        deliveryHealth = null;
        UpdateDeliveryGuide();
        if (projectPath == null)
        {
            if (NavPackages != null) NavPackages.Tag = "";
            DirectInstallStatusTitle.Text = StudioStrings.L("الحالة: لا يوجد مشروع مفتوح", "No project open");
            DirectInstallStatusDetail.Text = "";
            DirectRestoreButton.Visibility = Visibility.Collapsed;
            if (RemoveOldPatchesButton != null) RemoveOldPatchesButton.Visibility = Visibility.Collapsed;
            AcceptGameUpdateButton.Visibility = Visibility.Collapsed;
            orphanedLocaraPatches = [];
            if (GettextPoTargetBorder != null) GettextPoTargetBorder.Visibility = Visibility.Collapsed;
            if (UnityClassicRtlPluginBorder != null) UnityClassicRtlPluginBorder.Visibility = Visibility.Collapsed;
            if (GameMakerSettingsBorder != null) GameMakerSettingsBorder.Visibility = Visibility.Collapsed;
            if (UnrealSettingsBorder != null) UnrealSettingsBorder.Visibility = Visibility.Collapsed;
            ResetTargetLanguageSlotUi();
            ResetQaGateUi();
            return;
        }
        string path = projectPath;
        string password = ZipPassword?.Password ?? "";
        RefreshQaGate();
        InstallationOverview result;
        try
        {
            result = await Task.Run(() =>
            {
                using var project = ProjectStore.OpenReadOnly(path);
                return InstallationOverview.Read(project, password);
            });
        }
        catch (Exception error)
        {
            if (!IsLoaded || request != directInstallRefreshRequest || projectPath != path) return;
            ResetTargetLanguageSlotUi();
            TargetLanguageSlotHint.Text = L("تعذّر فحص اللغات المتاحة.", "Could not check available languages.");
            deliveryHealth = InPlaceInstallHealth.RecoveryRequired;
            UpdateDeliveryGuide();
            DirectInstallStatusTitle.Text = StudioStrings.L("تعذّر فحص حالة التثبيت", "Cannot check installation");
            DirectInstallStatusDetail.Text = StudioStrings.Error(error);
            DirectRestoreButton.Visibility = AcceptGameUpdateButton.Visibility = Visibility.Collapsed;
            if (RemoveOldPatchesButton != null) RemoveOldPatchesButton.Visibility = Visibility.Collapsed;
            orphanedLocaraPatches = [];
            NavPackages.Tag = StudioStrings.L("تحقّق !", "Check !");
            return;
        }

        if (!IsLoaded || request != directInstallRefreshRequest || projectPath != path) return;
        var (destination, inspection, engine, hasActivePot, siblingPos, savedPoTarget, languageSlots,
            savedLanguageSlot, rtlPlugin, includeRtlPlugin, gameMakerShape, warning, unrealDisplay, orphanedPatches) = result;
        if (warning != null && PackagesPage.IsSelected) Notify(StudioStrings.Diagnostic(warning), NoticeKind.Warning);
        orphanedLocaraPatches = orphanedPatches ?? [];
        deliveryHealth = inspection.Health;
        UpdateDeliveryGuide();
        var state = inspection.State;
        RefreshCompatibility(path, destination, engine);
        bool showUnityTmp = engine.Equals("unity", StringComparison.OrdinalIgnoreCase);
        ApplyGameMakerSettingsUi(engine, gameMakerShape);
        if (displayRevision == unrealDisplayRevision)
            ApplyUnrealSettingsUi(engine, unrealDisplay ?? UnrealArabicDisplayOptions.Default);
        UnityTmpSettingsBorder.Visibility = showUnityTmp ? Visibility.Visible : Visibility.Collapsed;
        ApplyUnityRtlPluginUi(showUnityTmp, destination, rtlPlugin, includeRtlPlugin);
        PopulateTargetLanguageSlotSelector(languageSlots, savedLanguageSlot);
        PopulateGettextPoTargetSelector(hasActivePot, siblingPos, savedPoTarget);
        if (NavPackages != null)
            NavPackages.Tag = StudioCardFormatting.FormatDirectInstallNavTag(inspection.Health, StudioStrings.English);
        bool needsRecovery = inspection.Health is InPlaceInstallHealth.RecoveryRequired or InPlaceInstallHealth.DifferentDestination;
        if (needsRecovery)
        {
            if (Directory.Exists(inspection.ReceiptDirectory))
            {
                RecoveryFolder.Content = L("فتح مجلد الاستعادة", "Open recovery folder");
                RecoveryFolder.Tag = inspection.ReceiptDirectory;
                RecoveryFolder.Visibility = Visibility.Visible;
            }
            DirectInstallStatusBorder.SetResourceReference(Border.BackgroundProperty, "WarningBg");
            DirectInstallStatusBorder.SetResourceReference(Border.BorderBrushProperty, "WarningFg");
            DirectInstallStatusTitle.SetResourceReference(TextBlock.ForegroundProperty, "WarningFg");
            DirectInstallStatusTitle.Text = inspection.Health == InPlaceInstallHealth.DifferentDestination
                ? L("تغيّر مجلد التثبيت", "Installation folder changed")
                : L("يلزم استعادة سجل التثبيت", "Installation recovery required");
            DirectInstallStatusDetail.Text = !English || inspection.Health == InPlaceInstallHealth.DifferentDestination
                ? StudioStrings.Diagnostic(inspection.Diagnostic)
                : inspection.RestoreDestination is { } recorded
                    ? $"Restore the original files at the recorded destination before reinstalling.\n{recorded}"
                    : $"The installation receipt is missing or invalid. Keep the backup and recover the original receipt before retrying.\n{inspection.ReceiptDirectory}";
            DirectRestoreButton.Visibility = inspection.RestoreDestination != null
                ? Visibility.Visible : Visibility.Collapsed;
            if (RemoveOldPatchesButton != null) RemoveOldPatchesButton.Visibility = Visibility.Collapsed;
            AcceptGameUpdateButton.Visibility = Visibility.Collapsed;
            orphanedLocaraPatches = [];
            return;
        }

        if (state == null)
        {
            if (orphanedLocaraPatches.Count > 0)
            {
                DirectInstallStatusBorder.SetResourceReference(Border.BackgroundProperty, "WarningBg");
                DirectInstallStatusBorder.SetResourceReference(Border.BorderBrushProperty, "WarningFg");
                DirectInstallStatusTitle.SetResourceReference(TextBlock.ForegroundProperty, "WarningFg");
                DirectInstallStatusTitle.Text = English
                    ? $"Previous Locara patch files found ({orphanedLocaraPatches.Count} files)"
                    : $"توجد ملفات تعريب Locara سابقة داخل اللعبة ({orphanedLocaraPatches.Count} ملفات)";
                DirectInstallStatusDetail.Text = English
                    ? $"{destination}\nReplace them directly with the new translation, or remove the old Locara patch files first."
                    : $"المسار: {destination}\nيمكنك استبدالها مباشرة بالتعريب الجديد عبر زر التثبيت، أو إزالة ملفات التعريب القديمة فقط.";
                DirectInstallButton.Content = L("تثبيت واستبدال التعريب السابق", "Install and replace old patches");
                DirectRestoreButton.Visibility = Visibility.Collapsed;
                if (RemoveOldPatchesButton != null) RemoveOldPatchesButton.Visibility = Visibility.Visible;
                AcceptGameUpdateButton.Visibility = Visibility.Collapsed;
            }
            else
            {
                DirectInstallStatusBorder.SetResourceReference(Border.BackgroundProperty, "BgElevated");
                DirectInstallStatusBorder.SetResourceReference(Border.BorderBrushProperty, "BorderSubtle");
                DirectInstallStatusTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
                DirectInstallStatusTitle.Text = L("الحالة: اللعبة على ملفاتها الأصلية", "Original game files in place");
                DirectInstallStatusDetail.Text = StudioCardFormatting.FormatDirectInstallOriginalDetail(destination, engine, English);
                DirectInstallButton.Content = L("ثبّت التعريب في اللعبة", "Install translation");
                DirectRestoreButton.Visibility = Visibility.Collapsed;
                if (RemoveOldPatchesButton != null) RemoveOldPatchesButton.Visibility = Visibility.Collapsed;
                AcceptGameUpdateButton.Visibility = Visibility.Collapsed;
            }
        }
        else if (state.ModifiedExternally)
        {
            orphanedLocaraPatches = [];
            DirectInstallStatusBorder.SetResourceReference(Border.BackgroundProperty, "WarningBg");
            DirectInstallStatusBorder.SetResourceReference(Border.BorderBrushProperty, "WarningFg");
            DirectInstallStatusTitle.SetResourceReference(TextBlock.ForegroundProperty, "WarningFg");
            DirectInstallStatusTitle.Text = StudioViewFormatting.FormatDirectInstallModifiedTitle(state.ModifiedCount, state.Files, English);
            DirectInstallStatusDetail.Text = StudioViewFormatting.FormatDirectInstallModifiedDetail(state.Destination, English);
            DirectInstallButton.Content = L("ثبّت التعريب في اللعبة", "Install translation");
            DirectRestoreButton.Visibility = Visibility.Collapsed;
            if (RemoveOldPatchesButton != null) RemoveOldPatchesButton.Visibility = Visibility.Collapsed;
            AcceptGameUpdateButton.Tag = state.Destination;
            AcceptGameUpdateButton.Visibility = Visibility.Visible;
        }
        else
        {
            orphanedLocaraPatches = [];
            DirectInstallStatusBorder.SetResourceReference(Border.BackgroundProperty, "SuccessBg");
            DirectInstallStatusBorder.SetResourceReference(Border.BorderBrushProperty, "SuccessFg");
            DirectInstallStatusTitle.SetResourceReference(TextBlock.ForegroundProperty, "SuccessFg");
            DirectInstallStatusTitle.Text = StudioViewFormatting.FormatDirectInstallActiveTitle(state.Files, English);
            string summaryLine = string.IsNullOrWhiteSpace(StudioStrings.Diagnostic(state.Summary)) ? "" : $"\n{StudioStrings.Diagnostic(state.Summary)}";
            string localTime = state.InstalledAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
            DirectInstallStatusDetail.Text = StudioViewFormatting.FormatDirectInstallActiveDetail(localTime, state.Destination, summaryLine, English);
            string installedLanguage = InstalledLanguageName(state.InstalledLocale);
            DirectInstallStatusDetail.Text += L($"\nاللغة التي حلّ التعريب المثبّت محلّها: {installedLanguage}",
                $"Language replaced by installed translation: {installedLanguage}");
            bool changeLanguage = TargetLanguageSlotSelector.SelectedItem is TargetLanguageSlot selected
                && IsInstallLanguageChange(state.InstalledLocale, selected.LocaleCode);
            DirectInstallButton.Content = changeLanguage
                ? L("طبّق اللغة المحدّدة على التعريب المثبّت", "Apply selected language to installed translation")
                : L("تحديث التعريب المثبّت", "Update installed translation");
            if (changeLanguage)
                TargetLanguageSlotHint.Text += L("\nاضغط «طبّق اللغة المحدّدة على التعريب المثبّت» ثم أكّد التغيير.",
                    "\nChoose Apply selected language to installed translation, then confirm the change.");
            DirectRestoreButton.Visibility = Visibility.Visible;
            if (RemoveOldPatchesButton != null) RemoveOldPatchesButton.Visibility = Visibility.Collapsed;
            AcceptGameUpdateButton.Visibility = Visibility.Collapsed;
        }
    }

    private async Task<bool> EnsureOriginalsBeforeActionAsync(string actionLabel)
    {
        if (projectPath == null) return true;
        string path = projectPath;
        InPlaceInstallInspection inspection;
        try
        {
            inspection = await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                return PackageInstaller.InspectInPlaceStatus(project);
            });
        }
        catch (Exception error)
        {
            if (IsLoaded && projectPath == path) Notify(StudioStrings.Error(error), NoticeKind.Error);
            return false;
        }
        if (!IsLoaded || projectPath != path) return false;
        if (inspection.Health is InPlaceInstallHealth.RecoveryRequired or InPlaceInstallHealth.DifferentDestination)
        {
            MessageBox.Show(this, StudioStrings.Diagnostic(inspection.Diagnostic), L("يلزم استعادة سجل التثبيت", "Installation recovery required"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        var state = inspection.State;
        if (state == null) return true;
        if (state.ModifiedExternally)
        {
            MessageBox.Show(this,
                StudioStrings.L("تغيّرت ملفات اللعبة خارجياً بعد التثبيت الدائم (مثل تحديث من Steam).\n", "Game files changed outside Locara after installation, possibly due to a Steam update.\n") +
                StudioStrings.L("اذهب إلى تبويب «التسليم» ← اضغط «اعتماد تحديث اللعبة الجديد» ثم أعد فحص الملفات أولاً.", "Go to Delivery, accept the game update and rescan first."),
                L("تحديث خارجي للعبة", "External game update"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        var answer = MessageBox.Show(this,
            (StudioStrings.English ? $"Translation installed in the game ({state.Files} files).\n" : $"التعريب مثبّت حالياً بشكل دائم داخل اللعبة ({state.Files} ملفات).\n") +
            (StudioStrings.English ? $"Locara needs the original files for {actionLabel}.\n\n" : $"لتنفيذ «{actionLabel}» يحتاج Locara إلى الملفات الأصلية أولاً.\n\n") +
            StudioStrings.L("هل تريد استعادة الملفات الأصلية تلقائياً الآن والمتابعة؟", "Restore the originals now and continue?"),
            StudioStrings.L("التعريب مثبّت داخل اللعبة", "Translation installed"),
            MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        if (answer != MessageBoxResult.OK) return false;

        await Run(async ct =>
        {
            int restored = await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                return PackageInstaller.RestoreInPlace(project, ct);
            }, ct);
            SetBuildDetails(() => (StudioStrings.English ? $"Restored {restored} original files for {actionLabel}." : $"استُعيدت الملفات الأصلية ({restored} ملفات) تمهيداً لـ {actionLabel}."));
            RefreshDirectInstallStatus();
        });
        try
        {
            return await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                return PackageInstaller.InspectInPlaceStatus(project).Health is InPlaceInstallHealth.Absent or InPlaceInstallHealth.VerifiedRestored;
            });
        }
        catch (Exception error)
        {
            if (IsLoaded && projectPath == path) Notify(StudioStrings.Error(error), NoticeKind.Error);
            return false;
        }
    }

    private static string RequireAvailableInstallLanguage(ProjectStore project, string password)
    {
        var choice = new ProjectService(project).ResolveTargetLanguageSlot(password);
        if (choice.SavedSlotUnavailable)
            throw new InvalidOperationException(L("اللغة المحفوظة غير متاحة. اختر لغة متاحة أو أعد اختيار اللغة الأصلية قبل التثبيت.",
                "The saved language is unavailable. Select an available language or explicitly choose the original before installing."));
        return choice.EffectiveSlot.LocaleCode;
    }

    private async void DirectInstallGame(object sender, RoutedEventArgs e)
    {
        if (projectPath == null || work != null || !SaveEdits()) return;
        string path = projectPath, password = ZipPassword.Password;
        if (!TrySyncSourceAdvancedSettings(path)) return;
        if (!await ConfirmCompatibility(path)) return;

        (string Destination, string? Running, InPlaceInstallInspection Existing, string Engine, string FontName, UnityArabicDisplayOptions UnityDisplay, string TargetLanguageSlot, PreBuildQaReport? Qa, IReadOnlyList<string> OrphanedPatches) precheck;
        try
        {
            precheck = await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                var projSettings = new ProjectSettings(project);
                string destination = PackageInstaller.ResolveInstallDestination(project);
                string? running = PackageInstaller.FindRunningExecutableIn(destination);
                var existing = PackageInstaller.InspectInPlaceStatus(project);
                string engine = projSettings.ScannedEngine;
                var font = projSettings.ResolveDisplayFont(CustomFontsDir);
                var unityDisplay = projSettings.ResolveUnityDisplayOptions();
                string targetSlot = RequireAvailableInstallLanguage(project, password);
                PreBuildQaReport? qa = null;
                try { qa = PreBuildQaGate.Evaluate(project); }
                catch (Exception) { /* QA summary is advisory; never block the install flow on a gate failure. */ }
                var orphaned = PackageInstaller.FindProjectPatches(projSettings, existing, destination);
                return (Destination: destination, Running: running, Existing: existing, Engine: engine, FontName: DisplayFont(font).DisplayName, UnityDisplay: unityDisplay, TargetLanguageSlot: targetSlot, Qa: qa, OrphanedPatches: orphaned);
            });
        }
        catch (Exception error)
        {
            if (IsLoaded && projectPath == path)
            {
                Notify(StudioStrings.Error(error), NoticeKind.Error);
                MessageBox.Show(this, StudioStrings.Error(error), "Locara", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            return;
        }
        if (!IsLoaded || projectPath != path || work != null) return;

        if (precheck.Running != null)
        {
            MessageBox.Show(this,
                English ? $"Close the game before installing ({precheck.Running})." : (StudioStrings.English ? $"Game running ({precheck.Running}).\nClose the game and retry installation." : $"اللعبة قيد التشغيل حالياً ({precheck.Running}).\nأغلق اللعبة أولاً ثم أعد الضغط على زر التثبيت."),
                L("أغلق اللعبة أولاً", "Close the game first"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (precheck.Existing.Health is InPlaceInstallHealth.RecoveryRequired or InPlaceInstallHealth.DifferentDestination)
        {
            MessageBox.Show(this, StudioStrings.Diagnostic(precheck.Existing.Diagnostic), L("يلزم استعادة سجل التثبيت", "Installation recovery required"), MessageBoxButton.OK, MessageBoxImage.Warning);
            RefreshDirectInstallStatus();
            return;
        }
        if (precheck.Existing.Health == InPlaceInstallHealth.ModifiedExternally)
        {
            MessageBox.Show(this,
                English ? "Review the external update and rescan before installing." : StudioStrings.L("تغيّرت ملفات اللعبة خارجياً بعد التثبيت السابق (مثل تحديث من Steam).\n", "Game files changed outside Locara since installation, possibly due to a Steam update.\n") +
                StudioStrings.L("اضغط «اعتماد تحديث اللعبة الجديد» ثم أعد فحص الملفات أولاً.", "Accept the game update and rescan first."),
                L("تحديث خارجي للعبة", "External game update"), MessageBoxButton.OK, MessageBoxImage.Warning);
            RefreshDirectInstallStatus();
            return;
        }

        if (precheck.Qa != null) ApplyQaReport(precheck.Qa);
        bool isUpdate = precheck.Existing.Health == InPlaceInstallHealth.Installed;
        string? installedLocale = precheck.Existing.State?.InstalledLocale;
        bool changeLanguage = isUpdate && IsInstallLanguageChange(installedLocale, precheck.TargetLanguageSlot);
        string heading = changeLanguage
            ? L("تأكيد تغيير لغة التعريب المثبّت", "Confirm installed language change")
            : isUpdate ? L("تأكيد تحديث التثبيت الدائم", "Confirm update") : L("تأكيد التثبيت النهائي داخل اللعبة", "Confirm installation");
        string actionDesc = isUpdate
            ? StudioStrings.L("سيستعيد Locara الملفات الأصلية تلقائياً ثم يعيد بناء الحزمة بأحدث ترجماتك وخطك المختار ويثبّتها مباشرة في اللعبة.", "Locara will restore the originals, rebuild with your latest translations and selected font, then install directly into the game.")
            : StudioStrings.L("سيبني Locara الحزمة النهائية ويحفظ نسخة احتياطية مؤكدة من الملفات الأصلية داخل المشروع قبل تثبيت الترجمة مباشرة في اللعبة.", "Locara will build the final package and verify a backup of the originals in the project before installing directly into the game.");
        string unityLine = precheck.Engine.Equals("unity", StringComparison.OrdinalIgnoreCase)
            ? (StudioStrings.English ? $"\n• Unity TMP wrapping ({precheck.UnityDisplay.WrapMode}) · font size ({precheck.UnityDisplay.ScaleLabel})" : $"\n• إعدادات Unity TMP: التفاف الأسطر ({precheck.UnityDisplay.WrapLabel}) · حجم الخط ({precheck.UnityDisplay.ScaleLabel})")
            : "";
        string selectedLanguage = PlayerLanguageWindow.NameFor(precheck.TargetLanguageSlot);
        string targetSlotLine = L($"\n• اللغة المحدّدة للتثبيت: {selectedLanguage}", $"\n• Selected install language: {selectedLanguage}");
        if (isUpdate)
        {
            string installedLanguage = InstalledLanguageName(installedLocale);
            targetSlotLine += L($"\n• اللغة المثبّتة حاليًا: {installedLanguage}", $"\n• Currently installed language: {installedLanguage}");
        }
        bool replaceOrphaned = precheck.OrphanedPatches.Count > 0;
        string orphanLine = replaceOrphaned
            ? (StudioStrings.English
                ? $"\n• {precheck.OrphanedPatches.Count} previous Locara patch file(s) will be permanently replaced or removed. Back them up first."
                : $"\n• سيُستبدل أو يُحذف نهائيًا {precheck.OrphanedPatches.Count} من ملفات التعريب السابقة. احتفظ بنسخة منها أولًا.")
            : "";
        string confirmText =
            $"{actionDesc}\n\n" +
            (StudioStrings.English ? $"• Detected game path\n{precheck.Destination}\n" : $"• مسار اللعبة التلقائي:\n{precheck.Destination}\n") +
            (StudioStrings.English ? $"• Selected font if supported by the engine · {precheck.FontName}{unityLine}{targetSlotLine}{orphanLine}\n\n" : $"• الخط المختار (عند دعم المحرك): {precheck.FontName}{unityLine}{targetSlotLine}{orphanLine}\n\n") +
            StudioStrings.L("يمكنك في أي وقت استعادة اللعبة الأصلية بضغطة واحدة من زر «إزالة التعريب واستعادة الأصل».", "Use Remove translation and restore originals to undo installation.");
        if (English)
        {
            string operation = isUpdate ? "Restore originals, rebuild and install the new translation."
                : "Back up and verify originals in this project, then install the translation.";
            confirmText = $"{operation}\n\n{precheck.Destination}{targetSlotLine}\nFont (where supported) · {precheck.FontName}{unityLine}{orphanLine}"
                + "\nKeep this project to restore the originals.";
        }
        confirmText += BuildQaConfirmSection(precheck.Qa);

        if (precheck.Qa is { BlockingScanErrors.Count: > 0 } blocked)
        {
            MessageBox.Show(this, L(blocked.Summary, "Resolve blocking scan errors in Files before installing."), "Locara", MessageBoxButton.OK, MessageBoxImage.Warning);
            SelectStage(FilesPage);
            ScanLogExpander.IsExpanded = true;
            return;
        }
        bool qaBlocked = precheck.Qa is { HasBlockers: true };
        string confirmTitle = qaBlocked
                ? heading + L(" — ⚠ أخطاء حرجة", " · Invalid lines will be skipped")
                : heading;
        if (MessageBox.Show(this, confirmText, confirmTitle, MessageBoxButton.OKCancel,
                qaBlocked ? MessageBoxImage.Warning : MessageBoxImage.Question,
                MessageBoxResult.Cancel) != MessageBoxResult.OK)
        {
            Notify(L("أُلغيت العملية.", "Cancelled."), NoticeKind.Cancelled);
            return;
        }

        await Run(async ct =>
        {
            string outputDir = Path.Combine(path, "outputs", "installed-" + Guid.NewGuid().ToString("N"));
            var (build, install, updatedExisting) = await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                string targetSlot = RequireAvailableInstallLanguage(project, password);
                if (!string.Equals(targetSlot, precheck.TargetLanguageSlot, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(L("تغيّر اختيار اللغة. أعد فتح تأكيد التثبيت.", "The language selection changed. Confirm installation again."));
                return PackageInstaller.DeployReviewedInPlace(project, outputDir, precheck.Destination,
                    precheck.OrphanedPatches, password, ct, precheck.TargetLanguageSlot);
            }, ct);
            packagePath = build.Directory;
            string InstallResultText() => (changeLanguage
                ? L("تم تبديل لغة التعريب.", "Translation language switched.")
                : updatedExisting ? L("تم تحديث التعريب.", "Translation updated.") : L("تم تثبيت التعريب.", "Translation installed."))
                + L($" اختر «{selectedLanguage}» داخل اللعبة لعرض العربية.", $" Select {selectedLanguage} in the game to display Arabic.");
            SetBuildDetails(() => $"{InstallResultText()}\n" +
                (StudioStrings.English ? $"• Exported {build.Translations:N0} lines\n" : $"• النصوص المصدّرة: {build.Translations:N0} نص\n") +
                (StudioStrings.English ? $"• Installed {install.Files} files in {precheck.Destination}\n" : $"• الملفات المثبّتة: {install.Files} ملفات في {precheck.Destination}\n") +
                (StudioStrings.English ? $"• Verified backup · {install.ReceiptDirectory}\n" : $"• النسخة الاحتياطية الآمنة: {install.ReceiptDirectory}\n") +
                StudioStrings.L($"يمكنك الآن تشغيل اللعبة مباشرة من Steam أو من أيقونتها بدون الحاجة لفتح Locara.", "You can now launch the game directly from Steam or its shortcut."));
            if (install.PatchCleanupIncomplete)
                Notify(L("تم التثبيت، لكن تعذّرت إزالة بعض الحزم القديمة. راجع ملفات التعريب السابقة قبل تشغيل اللعبة.",
                    "Installed, but old patch cleanup was incomplete. Check previous patches before starting the game."), NoticeKind.Warning);
            else
                Notify(InstallResultText(), NoticeKind.Success);
            RefreshDirectInstallStatus();
            UpdateOverview();
        });
    }

    private async void DirectRestoreGame(object sender, RoutedEventArgs e)
    {
        if (projectPath is not { } path || work != null) return;
        InPlaceInstallInspection inspection;
        try
        {
            inspection = await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                return PackageInstaller.InspectInPlaceStatus(project);
            });
        }
        catch (Exception error)
        {
            if (IsLoaded && projectPath == path) Notify(StudioStrings.Error(error), NoticeKind.Error);
            return;
        }
        if (!IsLoaded || projectPath != path || work != null) return;
        if (inspection.RestoreDestination is not { } destination)
        {
            RefreshDirectInstallStatus();
            return;
        }
        if (MessageBox.Show(this,
                English ? $"{StudioStrings.Diagnostic(inspection.Diagnostic)}\nRestore originals only in this destination?\n{destination}" :
                (StudioStrings.English ? $"{StudioStrings.Diagnostic(inspection.Diagnostic)}\nRestore originals only in this destination?\n{destination}" : $"{StudioStrings.Diagnostic(inspection.Diagnostic)}\nسيستعيد Locara الملفات الأصلية في هذه الوجهة فقط:\n{destination}\nهل تريد المتابعة؟"),
                L("استعادة ملفات اللعبة الأصلية", "Restore original game files"), MessageBoxButton.OKCancel,
                MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK)
        {
            Notify(L("أُلغيت العملية.", "Cancelled."), NoticeKind.Cancelled);
            return;
        }

        await Run(async ct =>
        {
            int restored = await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                return PackageInstaller.RestoreConfirmedDestination(project, destination, ct);
            }, ct);
            SetBuildDetails(() => restored == 0
                ? StudioStrings.L("ملفات اللعبة مطابقة للأصل بالفعل.", "Game files already match the originals.")
                : (StudioStrings.English ? $"Restored {restored} original files." : $"تمت استعادة {restored} ملفات أصلية بنجاح. عادت اللعبة إلى حالتها الأصلية بالكامل."));
            if (restored == 0) Notify(BuildLog.Text);
            else Notify(L("استُعيدت ملفات اللعبة الأصلية.", "Original game files restored."), NoticeKind.Success);
            RefreshDirectInstallStatus();
            UpdateOverview();
        });
    }

    private async void AcceptExternalGameUpdate(object sender, RoutedEventArgs e)
    {
        if (projectPath is not { } path || work != null || AcceptGameUpdateButton.Tag is not string destination) return;
        if (MessageBox.Show(this,
                English ? $"Destination\n{destination}\n\nKeep external changes, restore files that still match the translation and remove unchanged additions. The receipt and originals will be archived in project backups. Continue?" :
                (StudioStrings.English ? $"Installation destination\n{destination}\n\n" : $"وجهة التثبيت:\n{destination}\n\n") +
                StudioStrings.L("ستبقى الملفات المعدّلة خارجياً كما هي. سيستعيد Locara أصول الملفات التي ما زالت مطابقة للتعريب، ", "Externally modified files will stay untouched. Locara restores files that still match the translation ") +
                StudioStrings.L("ويزيل الملفات التي أضافها التعريب إذا لم تتغيّر.\n", "and removes unchanged files added by the translation.\n") +
                StudioStrings.L("سيُحفظ الإيصال وجميع النسخ الأصلية داخل مجلد backups في المشروع. هل تريد المتابعة؟", "The receipt and originals will be archived under backups in the project. Continue?"),
                L("اعتماد تحديث اللعبة الجديد", "Accept external update"), MessageBoxButton.OKCancel,
                MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK)
        {
            Notify(L("أُلغيت العملية.", "Cancelled."), NoticeKind.Cancelled);
            return;
        }

        await Run(async ct =>
        {
            string archive = await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                return PackageInstaller.AcceptExternalUpdate(project, destination, ct);
            }, ct);
            if (!IsLoaded || projectPath != path) return;
            SetBuildDetails(() => (StudioStrings.English ? $"Receipt and originals archived in\n{archive}\nRescan the game files." : $"حُفظ الإيصال والنسخ الأصلية في:\n{archive}\nأعد فحص الملفات قبل تثبيت التعريب مجدداً."));
            Notify(L("تم اعتماد تحديث اللعبة الجديد — أعد فحص الملفات الآن.", "Update accepted. Rescan before installing again."));
            RefreshDirectInstallStatus();
        });
    }

    private async void RemoveOldLocaraPatchesClick(object sender, RoutedEventArgs e)
    {
        if (projectPath is not { } path || work != null) return;
        (string Destination, IReadOnlyList<string> Patches) found;
        try
        {
            found = await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                string destination = PackageInstaller.ResolveInstallDestination(project);
                return (Destination: destination, Patches: PackageInstaller.FindProjectPatches(
                    new ProjectSettings(project), PackageInstaller.InspectInPlaceStatus(project), destination));
            });
        }
        catch (Exception error)
        {
            if (IsLoaded && projectPath == path) Notify(StudioStrings.Error(error), NoticeKind.Error);
            return;
        }
        if (!IsLoaded || projectPath != path || work != null) return;
        if (found.Patches.Count == 0)
        {
            RefreshDirectInstallStatus();
            return;
        }
        string prompt = English
            ? $"Remove {found.Patches.Count} previous Locara patch file(s) permanently from:\n{found.Destination}\n\nOriginal game files will not be modified."
            : $"هل تريد إزالة {found.Patches.Count} ملفات تعريب Locara سابقة نهائيًا من:\n{found.Destination}\n\nلن تُمسّ أي ملفات أصلية للعبة.";
        if (MessageBox.Show(this, prompt, L("إزالة ملفات التعريب القديمة", "Remove old Locara patches"),
                MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK)
        {
            Notify(L("أُلغيت العملية.", "Cancelled."), NoticeKind.Cancelled);
            return;
        }

        await Run(async ct =>
        {
            int removed = await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                return PackageInstaller.RemoveReviewedPatches(project, found.Destination, found.Patches, ct);
            }, ct);
            SetBuildDetails(() => English
                ? $"Removed {removed} old Locara patch file(s) from {found.Destination}."
                : $"تمت إزالة {removed} ملفات تعريب Locara قديمة من {found.Destination}.");
            Notify(L("أُزيلت ملفات التعريب القديمة بنجاح.", "Old Locara patch files removed."), NoticeKind.Success);
            RefreshDirectInstallStatus();
            UpdateOverview();
        });
    }
}
