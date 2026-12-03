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
    private int directInstallRefreshRequest;

    private async void RefreshDirectInstallStatus()
    {
        int request = ++directInstallRefreshRequest;
        if (projectPath == null)
        {
            if (NavPackages != null) NavPackages.Tag = "";
            DirectInstallStatusTitle.Text = "الحالة: لا يوجد مشروع مفتوح";
            DirectInstallStatusDetail.Text = "";
            DirectRestoreButton.Visibility = Visibility.Collapsed;
            AcceptGameUpdateButton.Visibility = Visibility.Collapsed;
            if (GettextPoTargetBorder != null) GettextPoTargetBorder.Visibility = Visibility.Collapsed;
            if (UnityClassicRtlPluginBorder != null) UnityClassicRtlPluginBorder.Visibility = Visibility.Collapsed;
            if (GameMakerSettingsBorder != null) GameMakerSettingsBorder.Visibility = Visibility.Collapsed;
            ResetTargetLanguageSlotUi();
            ResetQaGateUi();
            return;
        }
        string path = projectPath;
        string password = ZipPassword?.Password ?? "";
        RefreshQaGate();
        var result = await Task.Run(() =>
        {
            InPlaceInstallInspection? inspection = null;
            try
            {
                using var project = new ProjectStore(path);
                var projSettings = new ProjectSettings(project);
                string destination = "";
                try { destination = PackageInstaller.ResolveInstallDestination(project); } catch { }
                inspection = PackageInstaller.InspectInPlaceStatus(project);
                string engine = projSettings.ScannedEngine;
                var svc = new ProjectService(project);
                var (hasActivePot, siblingPos) = svc.GetGettextPoStatus();
                string savedPoTarget = projSettings.GettextPoTarget;
                IReadOnlyList<TargetLanguageSlot> languageSlots = [TargetLanguageSlot.DefaultOriginal];
                try { languageSlots = svc.DiscoverTargetLanguageSlots(password); } catch { }
                string savedLanguageSlot = projSettings.TargetLanguageSlot;
                var rtlInspection = engine.Equals("unity", StringComparison.OrdinalIgnoreCase)
                    ? UnityClassicRtlPlugin.Inspect(project)
                    : null;
                bool includeRtlPlugin = projSettings.IncludeClassicUnityRtlPlugin;
                bool gameMakerShape = projSettings.GameMakerShapeArabic;
                return (Destination: destination, Inspection: (InPlaceInstallInspection?)inspection, Engine: engine, HasActivePot: hasActivePot, SiblingPos: siblingPos, SavedPoTarget: savedPoTarget, LanguageSlots: languageSlots, SavedLanguageSlot: savedLanguageSlot, RtlPlugin: rtlInspection, IncludeRtlPlugin: includeRtlPlugin, GameMakerShape: gameMakerShape, Error: (string?)null);
            }
            catch (Exception error)
            {
                return (Destination: "", Inspection: inspection, Engine: "", HasActivePot: false, SiblingPos: new List<string>(), SavedPoTarget: "", LanguageSlots: (IReadOnlyList<TargetLanguageSlot>)[TargetLanguageSlot.DefaultOriginal], SavedLanguageSlot: "", RtlPlugin: (UnityRtlPluginInspection?)null, IncludeRtlPlugin: false, GameMakerShape: false, Error: (string?)error.Message);
            }
        });

        if (!IsLoaded || request != directInstallRefreshRequest || projectPath != path) return;
        var (destination, inspection, engine, hasActivePot, siblingPos, savedPoTarget, languageSlots, savedLanguageSlot, rtlPlugin, includeRtlPlugin, gameMakerShape, error) = result;
        var state = inspection?.State;
        bool showUnityTmp = engine.Equals("unity", StringComparison.OrdinalIgnoreCase);
        ApplyGameMakerSettingsUi(engine, gameMakerShape);
        UnityTmpSettingsBorder.Visibility = showUnityTmp ? Visibility.Visible : Visibility.Collapsed;
        ApplyUnityRtlPluginUi(showUnityTmp, destination, rtlPlugin, includeRtlPlugin);
        PopulateTargetLanguageSlotSelector(languageSlots, savedLanguageSlot);
        PopulateGettextPoTargetSelector(hasActivePot, siblingPos, savedPoTarget);
        if (NavPackages != null)
        {
            NavPackages.Tag = inspection?.Health switch
            {
                InPlaceInstallHealth.RecoveryRequired => "استعادة !",
                InPlaceInstallHealth.ModifiedExternally => "تحديث !",
                InPlaceInstallHealth.Installed => "مثبّت ✓",
                _ => ""
            };
        }
        bool needsRecovery = inspection?.Health == InPlaceInstallHealth.RecoveryRequired;
        if (needsRecovery || error != null)
        {
            DirectInstallStatusBorder.SetResourceReference(Border.BackgroundProperty, "WarningBg");
            DirectInstallStatusBorder.SetResourceReference(Border.BorderBrushProperty, "WarningFg");
            DirectInstallStatusTitle.SetResourceReference(TextBlock.ForegroundProperty, "WarningFg");
            DirectInstallStatusTitle.Text = needsRecovery ? "يلزم استعادة سجل التثبيت" : "تعذّر فحص حالة التثبيت";
            DirectInstallStatusDetail.Text = needsRecovery ? inspection!.Diagnostic : error;
            DirectRestoreButton.Visibility = Visibility.Collapsed;
            AcceptGameUpdateButton.Visibility = Visibility.Collapsed;
            return;
        }

        if (state == null)
        {
            DirectInstallStatusBorder.SetResourceReference(Border.BackgroundProperty, "BgElevated");
            DirectInstallStatusBorder.SetResourceReference(Border.BorderBrushProperty, "BorderSubtle");
            DirectInstallStatusTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            DirectInstallStatusTitle.Text = "الحالة: اللعبة على ملفاتها الأصلية";
            string engineLabel = string.IsNullOrWhiteSpace(engine) ? "" : $" · المحرك: {engine}";
            DirectInstallStatusDetail.Text = string.IsNullOrWhiteSpace(destination)
                ? "اختر مجلد اللعبة المصدر أولاً ليتم التعرّف على مسار التثبيت تلقائياً."
                : $"المسار المكتشف تلقائياً: {destination}{engineLabel}";
            DirectInstallButton.Content = "ثبّت التعريب داخل اللعبة (مع نسخة احتياطية)";
            DirectRestoreButton.Visibility = Visibility.Collapsed;
            AcceptGameUpdateButton.Visibility = Visibility.Collapsed;
        }
        else if (state.ModifiedExternally)
        {
            DirectInstallStatusBorder.SetResourceReference(Border.BackgroundProperty, "WarningBg");
            DirectInstallStatusBorder.SetResourceReference(Border.BorderBrushProperty, "WarningFg");
            DirectInstallStatusTitle.SetResourceReference(TextBlock.ForegroundProperty, "WarningFg");
            DirectInstallStatusTitle.Text = $"تنبيه: تغيّرت {state.ModifiedCount} ملفات داخل اللعبة خارجياً (تحديث رسمي للعبة)";
            DirectInstallStatusDetail.Text =
                $"المسار: {state.Destination}\n" +
                "اضغط «اعتماد تحديث اللعبة الجديد» ثم أعد فحص الملفات لمزامنة التحديث الجديد، وبعدها ثبّت الترجمة من جديد.";
            DirectInstallButton.Content = "ثبّت التعريب داخل اللعبة (مع نسخة احتياطية)";
            DirectRestoreButton.Visibility = Visibility.Collapsed;
            AcceptGameUpdateButton.Visibility = Visibility.Visible;
        }
        else
        {
            DirectInstallStatusBorder.SetResourceReference(Border.BackgroundProperty, "SuccessBg");
            DirectInstallStatusBorder.SetResourceReference(Border.BorderBrushProperty, "SuccessFg");
            DirectInstallStatusTitle.SetResourceReference(TextBlock.ForegroundProperty, "SuccessFg");
            DirectInstallStatusTitle.Text = $"الحالة: التعريب مثبّت دائماً داخل اللعبة ({state.Files} ملفات)";
            string summaryLine = string.IsNullOrWhiteSpace(state.Summary) ? "" : $"\n{state.Summary}";
            string localTime = state.InstalledAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
            DirectInstallStatusDetail.Text =
                $"تاريخ التثبيت: {localTime} · النسخة الاحتياطية الأصلية محفوظة بأمان داخل المشروع.\nالمسار: {state.Destination}{summaryLine}";
            DirectInstallButton.Content = "تحديث التثبيت الدائم (بأحدث ترجمة / خط)";
            DirectRestoreButton.Visibility = Visibility.Visible;
            AcceptGameUpdateButton.Visibility = Visibility.Collapsed;
        }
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
            Status.Text = shape
                ? "سيُشكَّل النص العربي مسبقاً عند بناء data.win — فعّله فقط إذا كان خط اللعبة لا يدعم الربط."
                : "سيُحفظ النص العربي منطقياً (UTF-8) في data.win — الوضع الافتراضي الموصى به.";
        }
        catch (Exception error) { Status.Text = error.Message; }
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

        UnityRtlPluginStatusBadge.Text = inspection.Summary;
        string badgeKey = inspection.Status switch
        {
            UnityRtlPluginStatus.InstalledStandalone or UnityRtlPluginStatus.InstalledWithPackage or UnityRtlPluginStatus.ReadyToInstall => "SuccessFg",
            UnityRtlPluginStatus.BepInExMissing or UnityRtlPluginStatus.ModifiedExternally => "WarningFg",
            _ => "TextMuted"
        };
        UnityRtlPluginStatusBadge.SetResourceReference(TextBlock.ForegroundProperty, badgeKey);
        UnityRtlPluginDetailText.Text = inspection.Guidance;

        bool canInstall = !string.IsNullOrWhiteSpace(destination)
            && inspection.Status is UnityRtlPluginStatus.ReadyToInstall or UnityRtlPluginStatus.BepInExMissing or UnityRtlPluginStatus.ModifiedExternally;
        InstallUnityRtlPluginBtn.Visibility = canInstall ? Visibility.Visible : Visibility.Collapsed;
        InstallUnityRtlPluginBtn.Content = inspection.Status == UnityRtlPluginStatus.ModifiedExternally
            ? "إعادة تثبيت ملحق الالتفاف"
            : "تثبيت ملحق الالتفاف الآن (مع نسخة احتياطية)";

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
            Status.Text = include
                ? "سيُرفق ملحق إصلاح التفاف الأسطر (Locara.UnityRtlFix) تلقائياً عند بناء أو تثبيت حزمة التعريب."
                : "أُلغي الإرفاق التلقائي لملحق الالتفاف مع حزم البناء.";
        }
        catch (Exception error) { Status.Text = error.Message; }
    }

    private async void InstallUnityRtlPluginClick(object sender, RoutedEventArgs e)
    {
        if (projectPath is not { } path || work != null || !SaveEdits()) return;
        await Run(async ct =>
        {
            var (installed, inspection) = await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                var res = UnityClassicRtlPlugin.InstallStandalone(project, ct);
                return (res, UnityClassicRtlPlugin.Inspect(project, ct));
            }, ct);
            BuildLog.Text = $"ثُبّت ملحق إصلاح الالتفاف ({installed.Files} ملفات) مع نسخة احتياطية SHA-256:\n" +
                $"• {UnityClassicRtlPlugin.PluginRelativePath}\n• {UnityClassicRtlPlugin.ConfigRelativePath}";
            Status.Text = inspection.HasBepInEx
                ? "✓ ثُبّت ملحق إصلاح الالتفاف بنجاح (BepInEx 5 مكتشف وجاهز)."
                : "ثُبّتت ملفات الملحق داخل BepInEx/plugins — تذكّر فك ضغط BepInEx 5 في مجلد اللعبة لتفعيله.";
            RefreshDirectInstallStatus();
        });
    }

    private async void RemoveUnityRtlPluginClick(object sender, RoutedEventArgs e)
    {
        if (projectPath is not { } path || work != null || !SaveEdits()) return;
        await Run(async ct =>
        {
            int restored = await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                return UnityClassicRtlPlugin.UninstallStandalone(project, ct);
            }, ct);
            BuildLog.Text = $"أُزيل ملحق إصلاح الالتفاف واستُعيدت الحالة الأصلية ({restored} ملفات).";
            Status.Text = "أُزيل ملحق إصلاح الالتفاف واستُعيدت الملفات الأصلية.";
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
                string fileName = System.IO.Path.GetFileName(poPath);
                GettextPoTargetSelector.Items.Add(new System.Windows.Controls.ComboBoxItem
                {
                    Tag = poPath,
                    Content = $"استبدال ملف لغة مثبّت داخل اللعبة (موصى به): {fileName}"
                });
            }
            GettextPoTargetSelector.Items.Add(new System.Windows.Controls.ComboBoxItem
            {
                Tag = "export-ar",
                Content = "تعديل القالب (.pot) + تصدير ملف عربي مستقل (*_ar.po)"
            });
            GettextPoTargetSelector.Items.Add(new System.Windows.Controls.ComboBoxItem
            {
                Tag = "pot-only",
                Content = "تعديل ملف القالب (.pot) فقط"
            });

            string effective = string.IsNullOrWhiteSpace(savedTarget) ? "export-ar" : savedTarget;
            System.Windows.Controls.ComboBoxItem? match = null;
            foreach (var obj in GettextPoTargetSelector.Items)
            {
                if (obj is System.Windows.Controls.ComboBoxItem item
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

    private void SelectGettextPoTarget(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (updatingGettextTarget || projectPath == null) return;
        if (GettextPoTargetSelector.SelectedItem is not System.Windows.Controls.ComboBoxItem item) return;
        string target = (item.Tag as string) ?? "";
        try
        {
            using var project = new ProjectStore(projectPath);
            new ProjectSettings(project).GettextPoTarget = target;
            Status.Text = target is "export-ar" or "pot-only"
                ? "تم حفظ خيار تصدير Gettext للمشروع."
                : $"سيُطبّق التعريب على «{System.IO.Path.GetFileName(target)}» عند التجربة والتثبيت (مع نسخة احتياطية كاملة).";
        }
        catch (Exception error)
        {
            Status.Text = error.Message;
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
            if (IsLoaded && projectPath == path) Status.Text = error.Message;
            return false;
        }
        if (!IsLoaded || projectPath != path) return false;
        if (inspection.Health == InPlaceInstallHealth.RecoveryRequired)
        {
            MessageBox.Show(this, inspection.Diagnostic, "يلزم استعادة سجل التثبيت", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        var state = inspection.State;
        if (state == null) return true;
        if (state.ModifiedExternally)
        {
            MessageBox.Show(this,
                "تغيّرت ملفات اللعبة خارجياً بعد التثبيت الدائم (مثل تحديث من Steam).\n" +
                "اذهب إلى تبويب «الحزم والتجربة» ← اضغط «اعتماد تحديث اللعبة الجديد» ثم أعد فحص الملفات أولاً.",
                "تحديث خارجي للعبة", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        var answer = MessageBox.Show(this,
            $"التعريب مثبّت حالياً بشكل دائم داخل اللعبة ({state.Files} ملفات).\n" +
            $"لتنفيذ «{actionLabel}» يحتاج Locara إلى الملفات الأصلية أولاً.\n\n" +
            "هل تريد استعادة الملفات الأصلية تلقائياً الآن والمتابعة؟",
            "التعريب مثبّت داخل اللعبة",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes);
        if (answer != MessageBoxResult.Yes) return false;

        await Run(async ct =>
        {
            int restored = await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                return PackageInstaller.RestoreInPlace(project, ct);
            }, ct);
            BuildLog.Text = $"استُعيدت الملفات الأصلية ({restored} ملفات) تمهيداً لـ {actionLabel}.";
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
            if (IsLoaded && projectPath == path) Status.Text = error.Message;
            return false;
        }
    }

    private async void DirectInstallGame(object sender, RoutedEventArgs e)
    {
        if (projectPath == null || work != null || !SaveEdits()) return;
        string path = projectPath, password = ZipPassword.Password;
        if (!TrySyncSourceAdvancedSettings(path)) return;

        (string Destination, string? Running, InPlaceInstallInspection Existing, string Engine, string FontName, UnityArabicDisplayOptions UnityDisplay, string TargetLanguageSlot, PreBuildQaReport? Qa) precheck;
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
                string targetSlot = projSettings.TargetLanguageSlot;
                PreBuildQaReport? qa = null;
                try { qa = PreBuildQaGate.Evaluate(project); }
                catch (Exception) { /* QA summary is advisory; never block the install flow on a gate failure. */ }
                return (Destination: destination, Running: running, Existing: existing, Engine: engine, FontName: font.DisplayName, UnityDisplay: unityDisplay, TargetLanguageSlot: targetSlot, Qa: qa);
            });
        }
        catch (Exception error)
        {
            if (IsLoaded && projectPath == path)
            {
                Status.Text = error.Message;
                MessageBox.Show(this, error.Message, "Locara", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            return;
        }
        if (!IsLoaded || projectPath != path || work != null) return;

        if (precheck.Running != null)
        {
            MessageBox.Show(this,
                $"اللعبة قيد التشغيل حالياً ({precheck.Running}).\nأغلق اللعبة أولاً ثم أعد الضغط على زر التثبيت.",
                "أغلق اللعبة أولاً", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (precheck.Existing.Health == InPlaceInstallHealth.RecoveryRequired)
        {
            MessageBox.Show(this, precheck.Existing.Diagnostic, "يلزم استعادة سجل التثبيت", MessageBoxButton.OK, MessageBoxImage.Warning);
            RefreshDirectInstallStatus();
            return;
        }
        if (precheck.Existing.Health == InPlaceInstallHealth.ModifiedExternally)
        {
            MessageBox.Show(this,
                "تغيّرت ملفات اللعبة خارجياً بعد التثبيت السابق (مثل تحديث من Steam).\n" +
                "اضغط «اعتماد تحديث اللعبة الجديد» ثم أعد فحص الملفات أولاً.",
                "تحديث خارجي للعبة", MessageBoxButton.OK, MessageBoxImage.Warning);
            RefreshDirectInstallStatus();
            return;
        }

        if (precheck.Qa != null) ApplyQaReport(precheck.Qa);
        bool isUpdate = precheck.Existing.Health == InPlaceInstallHealth.Installed;
        string heading = isUpdate ? "تأكيد تحديث التثبيت الدائم" : "تأكيد التثبيت النهائي داخل اللعبة";
        string actionDesc = isUpdate
            ? "سيستعيد Locara الملفات الأصلية تلقائياً ثم يعيد بناء الحزمة بأحدث ترجماتك وخطك المختار ويثبّتها مباشرة في اللعبة."
            : "سيبني Locara الحزمة النهائية ويحفظ نسخة احتياطية مؤكدة من الملفات الأصلية داخل المشروع قبل تثبيت الترجمة مباشرة في اللعبة.";
        string unityLine = precheck.Engine.Equals("unity", StringComparison.OrdinalIgnoreCase)
            ? $"\n• إعدادات Unity TMP: التفاف الأسطر ({precheck.UnityDisplay.WrapLabel}) · حجم الخط ({precheck.UnityDisplay.ScaleLabel})"
            : "";
        string targetSlotLine = !string.IsNullOrWhiteSpace(precheck.TargetLanguageSlot)
            ? $"\n• فتحة اللغة المستهدفة: {TargetLanguageSlotService.FormatSlotDisplayLabel(precheck.TargetLanguageSlot)} (تبقى الإنجليزية الأصلية سليمة)"
            : currentTargetLanguageSlots.Count > 1
                ? "\n• فتحة اللغة المستهدفة: استبدال اللغة الأصلية (الإنجليزية — افتراضي)"
                : "";
        string confirmText =
            $"{actionDesc}\n\n" +
            $"• مسار اللعبة التلقائي:\n{precheck.Destination}\n" +
            $"• الخط المختار (عند دعم المحرك): {precheck.FontName}{unityLine}{targetSlotLine}\n\n" +
            "يمكنك في أي وقت استعادة اللعبة الأصلية بضغطة واحدة من زر «إزالة التعريب واستعادة الأصل».";
        confirmText += BuildQaConfirmSection(precheck.Qa);

        bool qaScanBlocked = precheck.Qa is { BlockingScanErrors.Count: > 0 };
        bool qaBlocked = precheck.Qa is { HasBlockers: true };
        string confirmTitle = qaScanBlocked
            ? heading + " — ⛔ أخطاء فحص"
            : qaBlocked
                ? heading + " — ⚠ أخطاء حرجة"
                : heading;
        if (MessageBox.Show(this, confirmText, confirmTitle, MessageBoxButton.YesNo,
                qaBlocked ? MessageBoxImage.Warning : MessageBoxImage.Question,
                qaBlocked ? MessageBoxResult.No : MessageBoxResult.Yes) != MessageBoxResult.Yes)
            return;

        await Run(async ct =>
        {
            string outputDir = Path.Combine(path, "outputs", "installed-" + Guid.NewGuid().ToString("N"));
            var (build, install, updatedExisting) = await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                return PackageInstaller.DeployInPlace(project, outputDir, final: true, password: password, cancellation: ct);
            }, ct);
            packagePath = build.Directory;
            string verb = updatedExisting ? "تم تحديث التعريب المثبّت دائماً داخل اللعبة بنجاح!" : "تم تثبيت التعريب نهائياً داخل اللعبة بنجاح!";
            BuildLog.Text =
                $"{verb}\n" +
                $"• النصوص المصدّرة: {build.Translations:N0} نص\n" +
                $"• الملفات المثبّتة: {install.Files} ملفات في {precheck.Destination}\n" +
                $"• النسخة الاحتياطية الآمنة: {install.ReceiptDirectory}\n" +
                $"يمكنك الآن تشغيل اللعبة مباشرة من Steam أو من أيقونتها بدون الحاجة لفتح Locara.";
            Status.Text = verb;
            RefreshDirectInstallStatus();
            UpdateOverview();
        });
    }

    private async void DirectRestoreGame(object sender, RoutedEventArgs e)
    {
        if (projectPath == null) return;
        string path = projectPath;
        if (MessageBox.Show(this,
                "سيستعيد Locara جميع ملفات اللعبة الأصلية من النسخة الاحتياطية المحفوظة وتعود اللعبة كما كانت تماماً.\nهل تريد المتابعة؟",
                "استعادة ملفات اللعبة الأصلية", MessageBoxButton.YesNo,
                MessageBoxImage.Question, MessageBoxResult.Yes) != MessageBoxResult.Yes)
            return;

        await Run(async ct =>
        {
            int restored = await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                return PackageInstaller.RestoreInPlace(project, ct);
            }, ct);
            BuildLog.Text = restored == 0
                ? "ملفات اللعبة مطابقة للأصل بالفعل."
                : $"تمت استعادة {restored} ملفات أصلية بنجاح. عادت اللعبة إلى حالتها الأصلية بالكامل.";
            Status.Text = "استُعيدت ملفات اللعبة الأصلية.";
            RefreshDirectInstallStatus();
            UpdateOverview();
        });
    }

    private async void AcceptExternalGameUpdate(object sender, RoutedEventArgs e)
    {
        if (projectPath is not { } path || work != null) return;
        if (MessageBox.Show(this,
                "سيُحذف سجل التثبيت القديم فقط (دون مساس بترجماتك المحفوظة في قاعدة البيانات) لتتمكن من إعادة فحص ملفات اللعبة المحدّثة وتثبيت الترجمة عليها من جديد.\nهل تريد المتابعة؟",
                "اعتماد تحديث اللعبة الجديد", MessageBoxButton.YesNo,
                MessageBoxImage.Question, MessageBoxResult.Yes) != MessageBoxResult.Yes)
            return;

        try
        {
            await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                PackageInstaller.ClearInPlaceRecord(project);
            });
            if (!IsLoaded || projectPath != path) return;
            BuildLog.Text = "تم اعتماد التحديث الجديد. اذهب إلى تبويب «الملفات» واضغط «إعادة فحص» ثم أعد التثبيت الدائم.";
            Status.Text = "تم اعتماد تحديث اللعبة الجديد — أعد فحص الملفات الآن.";
            RefreshDirectInstallStatus();
        }
        catch (Exception error)
        {
            Status.Text = error.Message;
        }
    }
}
