using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Locara.Core;

internal sealed class SteamTrialJournal(
    string journals,
    Func<string, Process?> findRunning,
    Action<string, string> requireClosed,
    Action<string, InstallReceipt, Action> restore,
    string? fixedGameName = null)
{
    internal static readonly TimeSpan LaunchTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan StartupPollInterval = TimeSpan.FromMilliseconds(750);
    private static readonly TimeSpan ExitGracePollInterval = TimeSpan.FromMilliseconds(1000);

    private void RequireDestination(string directory, InstallReceipt receipt)
    {
        if (string.IsNullOrWhiteSpace(receipt.Destination) || !Path.IsPathFullyQualified(receipt.Destination)
            || !StringComparer.OrdinalIgnoreCase.Equals(JournalFor(receipt.Destination), directory))
            throw new InvalidDataException("وجهة إيصال التجربة غير مطابقة.");
    }

    // Once the trial has modified the game, caller cancellation must not interrupt cleanup.
    internal async Task<bool> Finish(string directory, string gameName, IProgress<string>? progress)
    {
        if (PackageInstaller.ReadTrial(directory) is not { } receipt) return false;
        RequireDestination(directory, receipt);
        bool observed = await WaitForExit(receipt.Destination, gameName, ReadLaunchDeadline(directory), progress, CancellationToken.None);
        progress?.Report($"جارٍ استعادة ملفات {gameName} الأصلية");
        restore(directory, receipt, () => requireClosed(receipt.Destination, gameName));
        File.Delete(Path.Combine(directory, "launch.json"));
        return observed;
    }

    internal async Task RecoverPending(IProgress<string>? progress, CancellationToken cancellation)
    {
        if (!Directory.Exists(journals)) return;
        Identity.RequireNoLinks(journals);
        foreach (string directory in Directory.EnumerateDirectories(journals))
        {
            cancellation.ThrowIfCancellationRequested();
            if (!File.Exists(Path.Combine(directory, "receipt.json"))) continue;
            FileStream journal;
            try { journal = LockJournal(directory); }
            catch (IOException error) when ((error.HResult & 0xFFFF) is 32 or 33) { continue; }
            using (journal)
            {
                try
                {
                    var receipt = PackageInstaller.ReadTrial(directory);
                    if (receipt == null) continue;
                    RequireDestination(directory, receipt);
                    string gameName = fixedGameName ?? Path.GetFileName(receipt.Destination);
                    progress?.Report($"Locara يتابع استعادة تجربة {gameName} السابقة");
                    await WaitForExit(receipt.Destination, gameName, ReadLaunchDeadline(directory), progress, cancellation);
                    cancellation.ThrowIfCancellationRequested();
                    restore(directory, receipt, () => requireClosed(receipt.Destination, gameName));
                    File.Delete(Path.Combine(directory, "launch.json"));
                    progress?.Report($"استُعيدت ملفات {gameName} الأصلية بعد التجربة السابقة.");
                }
                catch (Exception error) when (error is IOException or InvalidOperationException or ArgumentException
                    or InvalidDataException or UnauthorizedAccessException or JsonException)
                {
                    progress?.Report($"تحتاج تجربة {fixedGameName ?? "Steam"} إلى مراجعة\n" + error.Message + "\n" + directory);
                }
            }
        }
    }

    internal string JournalFor(string target) => Path.Combine(journals, Identity.Hash(
        Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(Path.GetFullPath(target)).ToUpperInvariant())));

    internal static FileStream LockJournal(string directory)
    {
        string path = Path.Combine(directory, "trial.lock");
        Identity.RequireNoLinks(path);
        Directory.CreateDirectory(directory);
        return File.Open(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private static DateTimeOffset ReadLaunchDeadline(string directory)
    {
        string path = Path.Combine(directory, "launch.json");
        Identity.RequireNoLinks(path);
        return File.Exists(path) ? JsonSerializer.Deserialize<DateTimeOffset>(File.ReadAllText(path)) : DateTimeOffset.MinValue;
    }

    private async Task<bool> WaitForExit(string target, string gameName, DateTimeOffset deadline,
        IProgress<string>? progress, CancellationToken cancellation)
    {
        bool observed = false;
        DateTimeOffset? firstAbsent = null;
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            DateTimeOffset now = DateTimeOffset.UtcNow;
            using Process? running = findRunning(target);
            if (running != null)
            {
                if (!observed) progress?.Report($"التجربة قيد التشغيل. أغلق {gameName} لاستعادة الملفات الأصلية.");
                observed = true;
                firstAbsent = null;
                try
                {
                    // Prefer the process handle to polling the executable path throughout play.
                    await running.WaitForExitAsync(cancellation);
                }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException)
                {
                    await Task.Delay(ExitGracePollInterval, cancellation);
                }
                continue;
            }
            if (observed)
            {
                firstAbsent ??= now;
                if (now - firstAbsent >= TimeSpan.FromSeconds(2)) return true;
                await Task.Delay(ExitGracePollInterval, cancellation);
            }
            else if (now >= deadline) return false;
            else await Task.Delay(StartupPollInterval, cancellation);
        }
    }
}
