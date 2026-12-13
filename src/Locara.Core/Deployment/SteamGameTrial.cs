using System.Diagnostics;

namespace Locara.Core;

public static class SteamGameTrial
{
    private static SteamTrialJournal Journal => new(Path.Combine(LocaraPaths.UserDataDirectory, "SteamTrials"),
        FindRunningProcessIn, RequireClosed, PackageInstaller.RestoreGenericTrial);

    public static SteamGame? FindSteamGame(string sourcePath)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(sourcePath) || !Directory.Exists(sourcePath))
            return null;
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourcePath));
        return SteamLibrary.Discover().FirstOrDefault(game =>
            StringComparer.OrdinalIgnoreCase.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(game.Directory)), root));
    }

    public static SteamGame ConfirmDestination(ProjectStore project, PackagePreview preview)
    {
        if (preview.ChangedFiles.Count == 0)
            throw new InvalidOperationException(preview.Notice.Length > 0 ? preview.Notice
                : "احفظ ترجمة لسطر واحد على الأقل ثم جرّبها داخل اللعبة.");
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("تشغيل تجربة Steam متاح على Windows.");

        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(project.Info.Source));
        Identity.RequireNoLinks(root);
        var game = FindSteamGame(root)
            ?? throw new InvalidOperationException("اختر مجلد لعبة مثبّتة فعلياً داخل مكتبة Steam.");
        return game;
    }

    public static Task<BuildResult> RunAsync(string projectDirectory, SteamGame game, string output,
        PackagePreview preview, string? password, IProgress<string>? progress, CancellationToken cancellation) =>
        RunCoreAsync(projectDirectory, game, output, preview, password, progress, cancellation, SteamTrialJournal.LaunchTimeout,
            () =>
            {
                using var launcher = Process.Start(new ProcessStartInfo($"steam://rungameid/{game.AppId}") { UseShellExecute = true });
            });

    internal static async Task<BuildResult> RunCoreAsync(string projectDirectory, SteamGame game, string output,
        PackagePreview preview, string? password, IProgress<string>? progress, CancellationToken cancellation,
        TimeSpan startupWindow, Action launch)
    {
        string target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(game.Directory));
        BuildResult build;
        var trial = Journal;
        using var journal = SteamTrialJournal.LockJournal(trial.JournalFor(target));
        string directory = Path.GetDirectoryName(journal.Name)!;
        if (PackageInstaller.ReadTrial(directory) != null)
            throw new InvalidOperationException("توجد تجربة سابقة تنتظر الاستعادة.");
        string launchRecord = Path.Combine(directory, "launch.json");
        File.Delete(launchRecord);

        using (var project = new ProjectStore(projectDirectory))
        {
            PackageInstaller.RequireNoPendingRecovery(project, cancellation);
            var confirmed = ConfirmDestination(project, preview);
            if (!StringComparer.OrdinalIgnoreCase.Equals(confirmed.Directory, target))
                throw new InvalidOperationException("تغيّرت وجهة التجربة بعد الموافقة.");
            RequireClosed(target, game.Name);
            progress?.Report("جارٍ بناء حزمة التجربة");
            build = new ProjectService(project).Build(output, final: false, password: password, cancellation: cancellation, reviewed: preview, overlayOnly: true);
            project.LastOutput = build.Directory;
        }

        bool sawGame = false;
        try
        {
            cancellation.ThrowIfCancellationRequested();
            progress?.Report($"جارٍ حفظ الأصل وتطبيق حزمة التجربة على {game.Name}");
            RequireClosed(target, game.Name);
            PackageInstaller.InstallGenericTrial(build.Directory, target, directory, () => RequireClosed(target, game.Name), cancellation);
            cancellation.ThrowIfCancellationRequested();
            RequireClosed(target, game.Name);

            progress?.Report($"جارٍ تشغيل {game.Name} عبر Steam");
            PackageInstaller.PublishTrialFile(launchRecord, DateTimeOffset.UtcNow + startupWindow);
            launch();
        }
        finally
        {
            sawGame = await trial.Finish(directory, game.Name, progress);
        }
        if (!sawGame)
            throw new InvalidOperationException($"لم تبدأ {game.Name} ضمن مهلة التشغيل. استُعيدت الملفات الأصلية.");
        return build;
    }

    public static Task RecoverPending(IProgress<string>? progress, CancellationToken cancellation) =>
        Journal.RecoverPending(progress, cancellation);

    private static void RequireClosed(string target, string gameName)
    {
        string? exe = PackageInstaller.FindRunningExecutableIn(target);
        if (exe != null)
            throw new InvalidOperationException($"أغلق {gameName} ({exe}) قبل تعديل ملفات هذا التثبيت.");
    }

    private static Process? FindRunningProcessIn(string gameDirectory)
    {
        if (!OperatingSystem.IsWindows() || !Directory.Exists(gameDirectory)) return null;
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameDirectory));
        var processes = Process.GetProcesses();
        Process? match = null;
        try
        {
            foreach (var process in processes)
            {
                if (match != null) { process.Dispose(); continue; }
                try
                {
                    string? image = PackageInstaller.TryGetProcessImagePath(process.Id);
                    if (image != null && Identity.Within(image, root))
                    {
                        match = process;
                        continue;
                    }
                }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                process.Dispose();
            }
            return match;
        }
        catch
        {
            match?.Dispose();
            throw;
        }
    }
}
