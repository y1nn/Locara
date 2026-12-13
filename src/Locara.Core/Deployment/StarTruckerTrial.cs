using System.ComponentModel;
using System.Diagnostics;

namespace Locara.Core;

public static class StarTruckerTrial
{
    private const string AppId = "2380050";
    private const string Executable = "Star Trucker.exe";
    private static SteamTrialJournal Journal => new(Path.Combine(LocaraPaths.UserDataDirectory, "Trials"),
        FindRunning, (target, _) => RequireClosed(target), PackageInstaller.RestoreTrial, "Star Trucker");

    public static string ConfirmDestination(ProjectStore project, PackagePreview preview)
    {
        if (!preview.ChangedFiles.Contains(StarTruckerCatalog.LanguageArchive, StringComparer.Ordinal)
            || !StarTruckerDisplay.AssetPaths.All(preview.ChangedFiles.Contains))
            throw new InvalidOperationException(preview.Notice.Length > 0 ? preview.Notice
                : "احفظ ترجمة لعبارة من قائمة Star Trucker ثم جرّبها داخل اللعبة.");
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("تشغيل تجربة Steam متاح على Windows.");

        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(project.Info.Source));
        Identity.RequireNoLinks(root);
        Identity.RequireNoLinks(Path.Combine(root, Executable));
        if (!File.Exists(Path.Combine(root, Executable)) || !SteamInstalledAt(root))
            throw new InvalidOperationException("اختر تثبيت Star Trucker الفعلي المسجّل في مكتبة Steam.");
        return root;
    }

    private static bool SteamInstalledAt(string root)
    {
        var candidates = SteamLibrary.Discover().Where(game => game.AppId == AppId
            && File.Exists(Path.Combine(game.Directory, Executable))).ToArray();
        return candidates.Length == 1 && StringComparer.OrdinalIgnoreCase.Equals(candidates[0].Directory, root);
    }

    public static Task<BuildResult> RunAsync(string projectDirectory, string target, string output,
        PackagePreview preview, string? password, IProgress<string>? progress, CancellationToken cancellation) =>
        RunCoreAsync(projectDirectory, target, output, preview, password, progress, cancellation, SteamTrialJournal.LaunchTimeout, StartSteam);

    private static void StartSteam()
    {
        using var launcher = Process.Start(new ProcessStartInfo($"steam://rungameid/{AppId}") { UseShellExecute = true });
    }

    internal static async Task<BuildResult> RunCoreAsync(string projectDirectory, string target, string output,
        PackagePreview preview, string? password, IProgress<string>? progress, CancellationToken cancellation,
        TimeSpan startupWindow, Action launch)
    {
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
            if (ConfirmDestination(project, preview) != target)
                throw new InvalidOperationException("تغيّرت وجهة التجربة بعد الموافقة.");
            RequireClosed(target);
            progress?.Report("جارٍ بناء حزمة التجربة");
            build = new ProjectService(project).Build(output, password: password, cancellation: cancellation, reviewed: preview);
            project.LastOutput = build.Directory;
        }
        bool sawGame = false;
        try
        {
            cancellation.ThrowIfCancellationRequested();
            progress?.Report("جارٍ حفظ الأصل وتطبيق حزمة التجربة");
            RequireClosed(target);
            PackageInstaller.InstallTrial(build.Directory, target, directory, () => RequireClosed(target), cancellation);
            cancellation.ThrowIfCancellationRequested();
            RequireClosed(target);

            progress?.Report("جارٍ تشغيل Star Trucker عبر Steam");
            PackageInstaller.PublishTrialFile(launchRecord, DateTimeOffset.UtcNow + startupWindow);
            launch();
        }
        finally
        {
            sawGame = await trial.Finish(directory, "Star Trucker", progress);
        }
        if (!sawGame)
            throw new InvalidOperationException("لم يبدأ Star Trucker ضمن مهلة التشغيل. استُعيدت الملفات الأصلية.");
        return build;
    }

    public static Task RecoverPending(IProgress<string>? progress, CancellationToken cancellation) =>
        Journal.RecoverPending(progress, cancellation);

    private static void RequireClosed(string target)
    {
        if (IsRunning(target))
            throw new InvalidOperationException("أغلق Star Trucker قبل تعديل ملفات هذا التثبيت.");
    }

    private static bool IsRunning(string target)
    {
        using Process? process = FindRunning(target);
        return process != null;
    }

    private static Process? FindRunning(string target)
    {
        string executable = Path.Combine(target, Executable);
        var candidates = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Executable));
        Process? matched = null;
        try
        {
            foreach (var process in candidates)
            {
                try
                {
                    if (process.HasExited) continue;
                    string? image = process.MainModule?.FileName;
                    if (image == null || StringComparer.OrdinalIgnoreCase.Equals(image, executable))
                    {
                        matched = process;
                        return matched;
                    }
                }
                catch (Win32Exception)
                {
                    if (!process.HasExited)
                    {
                        matched = process;
                        return matched;
                    }
                }
                catch (InvalidOperationException) { }
            }
            return null;
        }
        finally
        {
            foreach (var process in candidates)
            {
                if (!ReferenceEquals(process, matched)) process.Dispose();
            }
        }
    }
}
