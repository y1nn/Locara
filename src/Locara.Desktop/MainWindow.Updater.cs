using System.Diagnostics;
using System.IO;
using System.Windows;
using Locara.Core;

namespace Locara.Desktop;

/// <summary>Quiet GitHub Releases update checker and verified in-app self-updater (SHA-256).</summary>
public partial class MainWindow
{
    private bool loadingUpdatePref;
    private bool checkingUpdates;
    private ReleaseCheckResult? latestUpdateResult;
    private CancellationTokenSource? selfUpdateCts;
    private bool selfUpdating;

    private void InitializeUpdateCheckerUi()
    {
        var current = AppUpdateChecker.GetCurrentVersion();
        if (AppCurrentVersionText != null)
            AppCurrentVersionText.Text = current.ToTagString();

        bool enabled = AppUpdateChecker.ReadAutoCheckEnabled();
        loadingUpdatePref = true;
        try
        {
            if (AutoCheckUpdatesCheckBox != null)
                AutoCheckUpdatesCheckBox.IsChecked = enabled;
        }
        finally { loadingUpdatePref = false; }

        if (UpdateCheckStatusText != null)
        {
            UpdateCheckStatusText.Text = enabled
                ? (StudioStrings.English ? $"Current version {current.ToTagString()} · checks quietly at startup." : $"الإصدار الحالي {current.ToTagString()} — سيتحقّق البرنامج بهدوء عند التشغيل.")
                : (StudioStrings.English ? $"Automatic checks disabled. Check manually anytime. Current version {current.ToTagString()}." : $"التحقق التلقائي متوقف — يمكنك التحقق يدوياً في أي وقت (الإصدار الحالي {current.ToTagString()}).");
        }
    }

    private async Task CheckForUpdatesOnStartupAsync()
    {
        if (!AppUpdateChecker.ReadAutoCheckEnabled()) return;
        await CheckForUpdatesCoreAsync(manual: false, recoveryLifetime.Token);
    }

    private void AutoCheckUpdatesChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || loadingUpdatePref) return;
        bool enabled = AutoCheckUpdatesCheckBox?.IsChecked == true;
        try { AppUpdateChecker.WriteAutoCheckEnabled(enabled); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        if (!enabled)
        {
            if (UpdateAvailableBadge != null) UpdateAvailableBadge.Visibility = Visibility.Collapsed;
            if (UpdateCheckStatusText != null)
                UpdateCheckStatusText.Text = StudioStrings.L("أُوقف التحقق التلقائي من التحديثات — يمكنك التحقق يدوياً في أي وقت.", "Automatic checks disabled. Check manually anytime.");
        }
        else
        {
            if (UpdateCheckStatusText != null)
                UpdateCheckStatusText.Text = StudioStrings.L("فُعّل التحقق الهادئ من التحديثات عند التشغيل.", "Quiet startup checks enabled.");
            if (latestUpdateResult?.IsUpdateAvailable == true && UpdateAvailableBadge != null)
                UpdateAvailableBadge.Visibility = Visibility.Visible;
        }
    }

    private async void CheckUpdatesNowClick(object sender, RoutedEventArgs e)
    {
        await CheckForUpdatesCoreAsync(manual: true, recoveryLifetime.Token);
    }

    private async Task CheckForUpdatesCoreAsync(bool manual, CancellationToken cancellation)
    {
        if (checkingUpdates) return;
        checkingUpdates = true;
        if (manual)
        {
            if (CheckUpdatesNowButton != null) CheckUpdatesNowButton.IsEnabled = false;
            if (UpdateCheckStatusText != null) UpdateCheckStatusText.Text = StudioStrings.L("جارٍ التحقق من أحدث إصدار رسمي على GitHub…", "Checking the latest official GitHub release…");
        }

        try
        {
            var result = await AppUpdateChecker.CheckForUpdatesAsync(cancellation: cancellation);
            if (!IsLoaded || cancellation.IsCancellationRequested) return;

            latestUpdateResult = result;
            PresentUpdateResult(result, manual);
        }
        finally
        {
            checkingUpdates = false;
            if (manual && IsLoaded && CheckUpdatesNowButton != null)
                CheckUpdatesNowButton.IsEnabled = true;
        }
    }

    private void PresentUpdateResult(ReleaseCheckResult result, bool manual)
    {
        ApplySelfUpdateUi();
        if (result.IsUpdateAvailable)
        {
            string tag = result.LatestVersion!.Value.ToTagString();
            UpdateAtlasBadge(tag);
            if (UpdateAvailableBadge != null)
            {
                UpdateAvailableBadge.ToolTip = (StudioStrings.English ? $"Official update {tag} available · open release" : $"يتوفر إصدار رسمي أحدث ({tag}) — اضغط لفتح إعدادات التحديث (تحديث تلقائي موثّق أو صفحة GitHub)");
                UpdateAvailableBadge.Visibility = Visibility.Visible;
            }
            if (UpdateCheckStatusText != null)
                UpdateCheckStatusText.Text = (StudioStrings.English ? $"Official update {tag} available (current {result.CurrentVersion.ToTagString()})." : $"يتوفر إصدار رسمي أحدث: {tag} (الإصدار الحالي: {result.CurrentVersion.ToTagString()}).");
            if (OpenUpdateReleaseButton != null)
                OpenUpdateReleaseButton.Visibility = Visibility.Visible;
            if (manual)
                Notify((StudioStrings.English ? $"Locara update available ({tag})." : $"يتوفر إصدار رسمي أحدث من Locara ({tag})."));
        }
        else if (result.Status == ReleaseCheckStatus.UpToDate)
        {
            if (UpdateAvailableBadge != null) UpdateAvailableBadge.Visibility = Visibility.Collapsed;
            if (OpenUpdateReleaseButton != null) OpenUpdateReleaseButton.Visibility = Visibility.Collapsed;
            if (UpdateCheckStatusText != null)
                UpdateCheckStatusText.Text = (StudioStrings.English ? $"You have the latest official version ({result.CurrentVersion.ToTagString()})." : $"أنت تستخدم أحدث إصدار رسمي ({result.CurrentVersion.ToTagString()}).");
            if (manual)
                Notify((StudioStrings.English ? $"Locara is up to date ({result.CurrentVersion.ToTagString()})." : $"Locara محدّث إلى أحدث إصدار ({result.CurrentVersion.ToTagString()})."));
        }
        else if (manual)
        {
            if (UpdateCheckStatusText != null)
                UpdateCheckStatusText.Text = StudioStrings.L("تعذّر الوصول إلى GitHub Releases حالياً — تحقق من الاتصال أو حاول لاحقاً.", "GitHub Releases is currently unavailable. Try again later.");
            Notify(StudioStrings.L("تعذّر التحقق من التحديثات حالياً.", "Cannot check for updates right now."), NoticeKind.Error);
        }
    }

    private void OpenAvailableUpdateClick(object sender, RoutedEventArgs e)
    {
        Uri? url = latestUpdateResult?.ReleaseUrl;
        if (!AppUpdateChecker.IsTrustedReleaseUrl(url))
            url = AppUpdateChecker.OfficialReleasesPageUri;
        try
        {
            Process.Start(new ProcessStartInfo(url!.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception error)
        {
            Notify(StudioStrings.Error(error), NoticeKind.Error);
        }
    }

    private void UpdateBadgeClick(object sender, RoutedEventArgs e)
    {
        SelectStage(SettingsPage);
        SettingsTabApp.IsChecked = true;
        SettingsTabUpdates.IsExpanded = true;
        AppUpdatesSettingsCard?.BringIntoView();
    }

    private void ApplySelfUpdateUi()
    {
        if (SelfUpdateInstallButton == null) return;
        bool canSelfUpdate = latestUpdateResult?.CanSelfUpdate == true;
        SelfUpdateInstallButton.Visibility = canSelfUpdate ? Visibility.Visible : Visibility.Collapsed;
        SelfUpdateInstallButton.IsEnabled = canSelfUpdate && !selfUpdating;
        if (!selfUpdating && SelfUpdateProgressPanel != null)
            SelfUpdateProgressPanel.Visibility = Visibility.Collapsed;
    }

    private void SetSelfUpdateBusy(bool busy)
    {
        selfUpdating = busy;
        SelfUpdateInstallButton.IsEnabled = !busy && latestUpdateResult?.CanSelfUpdate == true;
        CheckUpdatesNowButton.IsEnabled = !busy;
        SelfUpdateProgressPanel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        SelfUpdateCancelButton.IsEnabled = busy;
        if (busy)
        {
            SelfUpdateProgressBar.Value = 0;
            SelfUpdateProgressBar.IsIndeterminate = true;
        }
        else
        {
            SelfUpdateProgressBar.IsIndeterminate = false;
        }
    }

    private void CancelSelfUpdateClick(object sender, RoutedEventArgs e)
    {
        selfUpdateCts?.Cancel();
        SelfUpdateCancelButton.IsEnabled = false;
    }

    private async void SelfUpdateInstallClick(object sender, RoutedEventArgs e)
    {
        if (work != null)
        {
            Notify(StudioStrings.L("انتظر اكتمال العملية الجارية قبل تحديث Locara.", "Wait for the current operation before updating Locara."), NoticeKind.Warning);
            return;
        }
        if (selfUpdating || latestUpdateResult is not { CanSelfUpdate: true } release) return;

        SelfUpdateEligibility eligibility = AppSelfUpdater.CheckInstallability();
        if (!eligibility.CanInstall)
        {
            string guidance =
                StudioStrings.L("لا يمكن تحديث هذه النسخة تلقائياً:\n", "Cannot automatically update this copy.\n") + StudioStrings.Diagnostic(eligibility.Reason) + "\n\n" +
                StudioStrings.L("يمكنك تنزيل الإصدار الجديد يدوياً من صفحة الإصدار على GitHub ثم استبدال ملفات البرنامج بها.", "Download the new version manually from GitHub Releases.");
            Notify(StudioStrings.L("التحديث التلقائي غير متاح لهذه النسخة — استخدم صفحة الإصدار على GitHub.", "Automatic updates are unavailable for this copy. Use GitHub Releases."));
            MessageBox.Show(this, guidance, StudioStrings.L("التحديث التلقائي غير متاح", "Automatic updates unavailable"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        string tag = release.LatestVersion?.ToTagString() ?? release.LatestTag ?? "";
        if (MessageBox.Show(this,
                (StudioStrings.English ? $"Locara will download version {tag} from the official GitHub repository and verify SHA-256 before installation.\nLocara will stay open until you approve restarting.\n\nContinue?" : $"سيُنزّل Locara الإصدار {tag} من GitHub الرسمي ويتحقق من بصمة SHA-256 قبل أي تثبيت.\nلن يُغلق البرنامج قبل موافقتك على إعادة التشغيل.\n\nهل تريد المتابعة؟"),
                StudioStrings.L("تنزيل التحديث الموثّق", "Download verified update"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes) != MessageBoxResult.Yes)
            return;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(recoveryLifetime.Token);
        selfUpdateCts = cts;
        SetSelfUpdateBusy(true);
        SelfUpdateProgressText.Text = StudioStrings.L("جارٍ بدء التنزيل…", "Starting download…");
        var progress = new Progress<UpdateDownloadProgress>(p =>
        {
            if (selfUpdateCts != cts || cts.IsCancellationRequested) return;
            SelfUpdateProgressBar.IsIndeterminate = p.TotalBytes is null or <= 0;
            if (!SelfUpdateProgressBar.IsIndeterminate)
                SelfUpdateProgressBar.Value = Math.Clamp(p.Percent, 0, 100);
            string size = p.TotalBytes is > 0
                ? (StudioStrings.English ? $"{p.BytesReceived / 1048576.0:0.0} / {p.TotalBytes.Value / 1048576.0:0.0} MB" : $"{p.BytesReceived / 1048576.0:0.0} / {p.TotalBytes.Value / 1048576.0:0.0} ميغابايت")
                : (StudioStrings.English ? $"{p.BytesReceived / 1048576.0:0.0} MB" : $"{p.BytesReceived / 1048576.0:0.0} ميغابايت");
            string stage = p.Stage switch
            {
                "download" => StudioStrings.L("تنزيل الحزمة", "Downloading package"),
                "sha256" => StudioStrings.L("جلب بصمة SHA-256", "Fetching SHA-256"),
                "verify" => StudioStrings.L("التحقق من البصمة", "Verifying checksum"),
                "extract" => StudioStrings.L("فك الضغط الآمن", "Extracting safely"),
                "ready" => StudioStrings.L("جاهز", "Ready"),
                _ => p.Stage
            };
            SelfUpdateProgressText.Text = $"{stage} — {size}";
        });

        StagedAppUpdate? staged = null;
        try
        {
            staged = await AppSelfUpdater.DownloadAndVerifyAsync(release, progress, cancellation: cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            if (!IsLoaded) return;
            SelfUpdateProgressPanel.Visibility = Visibility.Visible;
            SelfUpdateProgressBar.Value = 100;
            SelfUpdateProgressText.Text = (StudioStrings.English ? $"Version {staged.Tag} downloaded and SHA-256 verified." : $"✓ نُزّل الإصدار {staged.Tag} وتم التحقق من بصمة SHA-256.");

            if (work != null || preparingTeam || openingProject || !SaveEdits())
            {
                Notify(StudioStrings.L("التحديث جاهز لكن العملية الجارية تمنع إعادة التشغيل الآن — أعد المحاولة لاحقاً.", "Update ready. Finish the current operation before restarting."));
                return;
            }

            if (MessageBox.Show(this,
                    (StudioStrings.English ? $"Version {staged.Tag} downloaded and verified.\nLocara will close to apply the update and restart automatically, with rollback on failure.\n\nRestart now?" : $"تم تنزيل الإصدار {staged.Tag} والتحقق من سلامته.\nسيُغلق Locara الآن لتطبيق التحديث ثم يُعاد تشغيله تلقائياً (مع تراجع آمن عند الفشل).\n\nهل تريد إعادة التشغيل الآن؟"),
                    StudioStrings.L("إعادة التشغيل لتطبيق التحديث", "Restart to apply update"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes) != MessageBoxResult.Yes)
            {
                Notify(StudioStrings.L("لم يُطبّق التحديث. يمكنك إعادة المحاولة في أي وقت.", "Update pending. Retry whenever you are ready."), NoticeKind.Warning);
                return;
            }

            cts.Token.ThrowIfCancellationRequested();
            if (work != null || preparingTeam || openingProject || !SaveEdits()) return;
            AppSelfUpdater.LaunchSwapAndRestart(staged);
            staged = null;
            selfUpdateCts = null;
            Application.Current.Shutdown();
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            Notify(StudioStrings.L("أُلغي تنزيل التحديث.", "Update download cancelled."), NoticeKind.Cancelled);
            SelfUpdateProgressText.Text = StudioStrings.L("أُلغي التنزيل ولم يتغيّر شيء.", "Download cancelled. Nothing changed.");
        }
        catch (Exception error)
        {
            Notify(StudioStrings.Error(error), NoticeKind.Error);
        }
        finally
        {
            if (staged != null) TryDeleteStagedUpdate(staged);
            selfUpdateCts = null;
            if (IsLoaded) SetSelfUpdateBusy(false);
        }

    }

    private static void TryDeleteStagedUpdate(StagedAppUpdate staged)
    {
        try
        {
            if (Directory.Exists(staged.StagingDirectory))
                Directory.Delete(staged.StagingDirectory, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup of the staging directory.
        }
    }
}
