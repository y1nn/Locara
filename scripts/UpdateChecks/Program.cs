using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Locara.Core;
using Microsoft.Win32.SafeHandles;

static class Program
{
    private const string OfflineProxy = "http://127.0.0.1:1";
    private const string InvalidProviderUrl = "http://field-check.invalid";
    private const string DesktopExecutable = AppSelfUpdater.DesktopExecutableName;

    public static int Main(string[] args)
    {
        if (args.Length == 4 && args[0] == "--worker")
        {
            string logPath = Path.Combine(args[1], "field-check.log");
            using var log = new StreamWriter(logPath) { AutoFlush = true };
            Console.SetOut(log);
            try
            {
                Run(args[1], args[2], args[3]);
                return 0;
            }
            catch (Exception error)
            {
                Console.WriteLine(error);
                return 1;
            }
        }

        if (args.Length != 3)
            throw new ArgumentException("Expected a test root, previous executable and candidate package.");

        string root = args[0];
        try
        {
            return HiddenDesktop.Run(args);
        }
        finally
        {
            string logPath = Path.Combine(root, "field-check.log");
            if (File.Exists(logPath))
                Console.Write(File.ReadAllText(logPath));
        }
    }

    private static void Run(string root, string previous, string package)
    {
        HiddenDesktop.VerifyCurrentDesktop();
        string profile = Directory.CreateDirectory(Path.Combine(root, "مستخدم جديد 日本")).FullName;
        string local = Path.Combine(profile, "AppData", "Local");
        string userData = Directory.CreateDirectory(Path.Combine(local, "Locara")).FullName;
        string roaming = Directory.CreateDirectory(Path.Combine(profile, "AppData", "Roaming")).FullName;
        string temp = Directory.CreateDirectory(Path.Combine(root, "temp")).FullName;
        string bundle = Directory.CreateDirectory(Path.Combine(root, "bundle")).FullName;
        string blockedBundle = Path.Combine(root, "blocked-bundle");
        File.WriteAllText(blockedBundle, "The failure fixture prevents bundle extraction.");
        Environment.SetEnvironmentVariable("USERPROFILE", profile);
        Environment.SetEnvironmentVariable("LOCALAPPDATA", local);
        Environment.SetEnvironmentVariable("APPDATA", roaming);
        Environment.SetEnvironmentVariable("TMP", temp);
        Environment.SetEnvironmentVariable("TEMP", temp);
        Environment.SetEnvironmentVariable("DOTNET_BUNDLE_EXTRACT_BASE_DIR", bundle);
        Environment.SetEnvironmentVariable("DOTNET_DISABLE_GUI_ERRORS", "1");
        foreach (string proxy in new[] { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY" })
            Environment.SetEnvironmentVariable(proxy, OfflineProxy);

        Require(string.Equals(LocaraPaths.UserDataDirectory, userData, StringComparison.OrdinalIgnoreCase),
            "The Windows known folder did not resolve to the isolated Locara profile.");
        AppUpdateChecker.WriteAutoCheckEnabled(false);
        Require(!AppUpdateChecker.ReadAutoCheckEnabled(), "Could not disable the live updater.");
        string providerId = "field-" + Guid.NewGuid().ToString("N");
        File.WriteAllText(Path.Combine(userData, "provider-profiles.json"), JsonSerializer.Serialize(new
        {
            ActiveProfileId = providerId,
            Profiles = new[] { new
            {
                Id = providerId,
                Name = "Field check",
                Provider = "openai-compatible",
                BaseUrl = InvalidProviderUrl,
                Region = "",
                Model = ""
            }}
        }));
        Console.WriteLine("Isolated Locara profile verified. Live update checks disabled.");

        string previousHash = Digest(previous);
        Console.WriteLine($"Previous: {FileVersionInfo.GetVersionInfo(previous).ProductVersion} {previousHash}");
        var failures = new List<Exception>();
        foreach ((string scenario, string? extraction, bool locked) in new[]
        {
            ("accepted", (string?)null, false),
            ("rollback", blockedBundle, false),
            ("locked", blockedBundle, true)
        })
        {
            try
            {
                RunScenario(scenario, root, previous, previousHash, package, extraction, locked);
            }
            catch (Exception error)
            {
                Console.WriteLine($"{scenario}: FAILED: {error.Message}");
                failures.Add(error);
            }
        }
        if (failures.Count > 0)
            throw new AggregateException("One or more updater scenarios failed.", failures);
    }

    private static void RunScenario(
        string name, string root, string previous, string previousHash, string package, string? blockedBundle, bool lockDestination)
    {
        string scenario = Directory.CreateDirectory(Path.Combine(root, "تحديث 日本", name)).FullName;
        string install = Directory.CreateDirectory(Path.Combine(scenario, "تثبيت البرنامج")).FullName;
        string installed = Path.Combine(install, DesktopExecutable);
        string backup = installed + ".bak";
        string sentinel = Path.Combine(install, "keep.txt");
        File.Copy(previous, installed);
        File.SetLastWriteTimeUtc(installed, new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        File.WriteAllText(sentinel, "synthetic installation data");

        var eligibility = AppSelfUpdater.CheckInstallability(install);
        Require(eligibility.CanInstall, $"Installability check failed: {eligibility.Reason}");

        using var handler = new LocalReleaseFiles(package);
        using var http = new HttpClient(handler);
        var files = new Uri(AppUpdateChecker.OfficialReleasesPageUri.AbsoluteUri + "/download/v999.0.0/");
        var release = new ReleaseCheckResult(ReleaseCheckStatus.UpdateAvailable, new SemanticVersion(0, 0, 0),
            LatestTag: "v999.0.0", PackageAssetUrl: new Uri(files, AppUpdateChecker.WindowsPackageAssetName),
            Sha256AssetUrl: new Uri(files, AppUpdateChecker.WindowsPackageSha256AssetName),
            PackageAssetSize: new FileInfo(package).Length);
        StagedAppUpdate update = AppSelfUpdater.DownloadAndVerifyAsync(release,
            stagingRoot: Path.Combine(scenario, "staging"), httpClient: http).GetAwaiter().GetResult();
        Require(handler.RequestCount == 2, "Expected exactly two local HTTP fixture requests.");
        string extracted = Path.Combine(update.ExtractedDirectory, DesktopExecutable);
        string updateHash = Digest(extracted);
        Require(updateHash != previousHash, "Previous and candidate must be different executables.");
        Console.WriteLine($"{name}: staged {FileVersionInfo.GetVersionInfo(extracted).ProductVersion}, executable {updateHash}, ZIP {update.VerifiedSha256}");

        string trace = Path.Combine(scenario, "candidate-host.log");
        using var original = StartDesktop(installed, Path.Combine(scenario, "original-host.log"));
        try
        {
            WaitForWindow(original);
            var command = AppSelfUpdater.CreateSwapStartInfo(original.Id, update, install);
            command.RedirectStandardError = true;
            SetTestProcessEnvironment(command);
            command.Environment["DOTNET_HOST_TRACE"] = "1";
            command.Environment["DOTNET_HOST_TRACEFILE"] = trace;
            if (blockedBundle is not null)
                command.Environment["DOTNET_BUNDLE_EXTRACT_BASE_DIR"] = blockedBundle;

            var errors = new ConcurrentQueue<string>();
            using var swap = new Process { StartInfo = command };
            swap.ErrorDataReceived += (_, error) =>
            {
                if (!string.IsNullOrEmpty(error.Data))
                    errors.Enqueue(error.Data);
            };
            Require(swap.Start(), "Could not start the swap helper.");
            swap.BeginErrorReadLine();
            Require(!swap.WaitForExit(600), "The updater exited before the original desktop.");
            Require(!File.Exists(backup), "The updater attempted to replace a running installation.");
            StopDesktop(original);

            WaitUntil(() => File.Exists(trace), TimeSpan.FromSeconds(30), "The candidate executable did not start.");
            if (blockedBundle is not null)
            {
                Require(File.Exists(backup) && Digest(backup) == previousHash,
                    "The original backup was absent or changed during candidate startup.");
                Require(Digest(installed) == updateHash, "The candidate was never installed.");
            }

            using (FileStream? destinationLock = lockDestination
                ? File.Open(installed, FileMode.Open, FileAccess.Read, FileShare.Read)
                : null)
            {
                Require(swap.WaitForExit(85000), "The swap helper did not exit within its expected time.");
                Console.WriteLine($"{name}: production swap exit {swap.ExitCode}.");
                foreach (string error in errors)
                    Console.WriteLine($"{name}: cmd stderr: {error}");
                if (lockDestination)
                {
                    Require(Digest(installed) == updateHash, "The locked candidate changed during rollback.");
                    Require(File.Exists(backup) && Digest(backup) == previousHash, "The rollback backup did not survive the lock.");
                    Require(!AppSelfUpdater.CheckInstallability(install).CanInstall,
                        "Another update was allowed while the recovery backup still existed.");
                    Console.WriteLine($"{name}: rollback preserved the verified backup and blocked a further update.");
                }
            }

            Require(!Directory.EnumerateFiles(install, ".locara-ready-*").Any(), "A startup marker remained.");
            Require(File.ReadAllText(sentinel) == "synthetic installation data", "Unrelated installation data changed.");
            if (blockedBundle is null)
            {
                Require(!Directory.Exists(update.StagingDirectory) && !File.Exists(backup),
                    "Startup was accepted but update staging or the original backup remained.");
                Require(Digest(installed) == updateHash, "The installed executable did not match the candidate.");
                Console.WriteLine($"{name}: WPF startup acknowledgement confirmed and update staging cleaned.");
                Require(swap.ExitCode == 0, $"Expected successful swap exit 0, got {swap.ExitCode}.");
                return;
            }

            Require(swap.ExitCode == 1, $"Expected failed swap exit 1, got {swap.ExitCode}.");
            Require(File.ReadLines(trace).Any(line => line.Contains("Failure processing application bundle.", StringComparison.Ordinal)),
                "The candidate host did not report the injected extraction failure.");
            Require(Directory.Exists(update.StagingDirectory), "The failed update evidence was removed.");
            if (lockDestination)
            {
                File.Copy(backup, installed, overwrite: true);
                Require(Digest(installed) == previousHash, "Manual recovery failed hash verification.");
                File.Delete(backup);
            }
            Require(Digest(installed) == previousHash && !File.Exists(backup),
                "Failure did not leave the original executable active and remove the backup.");
            using Process recovered = StartDesktop(installed, Path.Combine(scenario, "recovered-host.log"));
            try
            {
                WaitForWindow(recovered);
                Require(AppSelfUpdater.CheckInstallability(install).CanInstall, "The recovered installation failed preflight.");
                Console.WriteLine($"{name}: verified original executable opened a WPF window after recovery.");
            }
            finally
            {
                StopDesktop(recovered);
            }
        }
        finally
        {
            StopDesktop(original);
        }
    }

    private static Process StartDesktop(string executable, string trace)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executable)!
        };
        SetTestProcessEnvironment(start);
        start.Environment["DOTNET_HOST_TRACE"] = "1";
        start.Environment["DOTNET_HOST_TRACEFILE"] = trace;
        return Process.Start(start) ?? throw new InvalidOperationException("Could not start the standalone desktop.");
    }

    private static void SetTestProcessEnvironment(ProcessStartInfo start)
    {
        var swapPaths = start.Environment.Where(pair => pair.Key.StartsWith("LOCARA_SWAP_", StringComparison.Ordinal)).ToArray();
        start.Environment.Clear();
        foreach (var pair in swapPaths) start.Environment[pair.Key] = pair.Value;
        foreach (string name in new[]
        {
            "USERPROFILE", "APPDATA", "LOCALAPPDATA", "TEMP", "TMP",
            "DOTNET_BUNDLE_EXTRACT_BASE_DIR", "DOTNET_DISABLE_GUI_ERRORS", "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY"
        })
        {
            start.Environment[name] = Environment.GetEnvironmentVariable(name);
        }
        string system = Environment.SystemDirectory;
        string windows = Path.GetDirectoryName(system)!;
        start.Environment["Path"] = system;
        start.Environment["ComSpec"] = Path.Combine(system, "cmd.exe");
        start.Environment["SystemRoot"] = windows;
        start.Environment["WINDIR"] = windows;
    }

    private static void WaitForWindow(Process process)
    {
        var timer = Stopwatch.StartNew();
        var observed = new HashSet<string>();
        while (timer.Elapsed < TimeSpan.FromSeconds(35))
        {
            if (process.HasExited)
                throw new InvalidOperationException($"The standalone desktop exited early ({process.ExitCode}).");
            foreach ((string className, string title) in HiddenDesktop.WindowsFor(process.Id))
            {
                if (className.StartsWith("HwndWrapper[", StringComparison.Ordinal)
                    && title.StartsWith("Locara", StringComparison.Ordinal))
                {
                    return;
                }
                observed.Add(className + " " + (title.Length == 0 ? "(untitled)" : title));
            }
            Thread.Sleep(100);
        }
        throw new TimeoutException("The standalone desktop did not open a Locara WPF window. Observed: "
            + (observed.Count == 0 ? "(no windows)" : string.Join(", ", observed)));
    }

    private static void StopDesktop(Process process)
    {
        if (process.HasExited)
            return;
        if (process.CloseMainWindow() && process.WaitForExit(5000))
            return;
        process.Kill();
        Require(process.WaitForExit(5000), "The isolated desktop did not stop.");
    }

    private static void WaitUntil(Func<bool> ready, TimeSpan timeout, string error)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < timeout)
        {
            if (ready())
                return;
            Thread.Sleep(100);
        }
        throw new TimeoutException(error);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private static string Digest(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private sealed class LocalReleaseFiles(string package) : HttpMessageHandler
    {
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string filename = Path.GetFileName(request.RequestUri!.AbsolutePath);
            string local = filename switch
            {
                AppUpdateChecker.WindowsPackageAssetName => package,
                AppUpdateChecker.WindowsPackageSha256AssetName => package + ".sha256",
                _ => throw new InvalidOperationException("An unexpected update asset was requested.")
            };
            RequestCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(File.OpenRead(local))
            });
        }
    }
}

static class HiddenDesktop
{
    public static void VerifyCurrentDesktop()
    {
        var name = new StringBuilder(128);
        Check(GetUserObjectInformationW(CurrentDesktop(), 2, name, (uint)name.Capacity * sizeof(char), out _));
        if (!name.ToString().StartsWith("LocaraField-", StringComparison.Ordinal))
            throw new InvalidOperationException("The update test worker is not running on its private desktop.");
    }

    public static IReadOnlyList<(string ClassName, string Title)> WindowsFor(int processId)
    {
        var windows = new List<(string, string)>();
        bool enumerated = EnumDesktopWindows(CurrentDesktop(), (window, _) =>
        {
            GetWindowThreadProcessId(window, out uint windowProcessId);
            if (windowProcessId == (uint)processId)
            {
                var className = new StringBuilder(256);
                var title = new StringBuilder(256);
                GetClassNameW(window, className, className.Capacity);
                GetWindowTextW(window, title, title.Capacity);
                windows.Add((className.ToString(), title.ToString()));
            }
            return true;
        }, IntPtr.Zero);
        if (!enumerated && Marshal.GetLastPInvokeError() != 0)
            throw new Win32Exception();
        return windows;
    }

    public static int Run(string[] args)
    {
        // Give the worker and every process it starts a private, unswitched desktop.
        string desktopName = "LocaraField-" + Guid.NewGuid().ToString("N");
        IntPtr desktop = CreateDesktopW(desktopName, IntPtr.Zero, IntPtr.Zero, 0, 0xC7, IntPtr.Zero);
        if (desktop == IntPtr.Zero)
            throw new Win32Exception();
        try
        {
            using SafeFileHandle job = CreateJobObjectW(IntPtr.Zero, null);
            if (job.IsInvalid)
                throw new Win32Exception();
            var limits = new JobLimits();
            limits.Basic.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            Check(SetInformationJobObject(job, 9, ref limits, (uint)Marshal.SizeOf<JobLimits>()));

            string dotnet = Environment.ProcessPath!;
            string assembly = typeof(Program).Assembly.Location;
            string command = string.Join(" ", new[] { dotnet, assembly, "--worker" }.Concat(args).Select(Quote));
            var startup = new StartupInfo { Size = (uint)Marshal.SizeOf<StartupInfo>(), Desktop = desktopName };
            Check(CreateProcessW(dotnet, new StringBuilder(command), IntPtr.Zero, IntPtr.Zero, false,
                0x08000004, IntPtr.Zero, null, ref startup, out var processInfo)); // NO_WINDOW | SUSPENDED
            using var process = new SafeFileHandle(processInfo.Process, ownsHandle: true);
            using var thread = new SafeFileHandle(processInfo.Thread, ownsHandle: true);
            if (!AssignProcessToJobObject(job, process))
            {
                var error = new Win32Exception();
                TerminateProcess(process, 1);
                throw error;
            }

            Check(ResumeThread(thread) != uint.MaxValue);
            if (WaitForSingleObject(process, 300000) != 0)
                throw new TimeoutException("The private updater worker did not exit within five minutes.");
            Check(GetExitCodeProcess(process, out uint exitCode));
            return (int)exitCode;
        }
        finally
        {
            CloseDesktop(desktop);
        }
    }

    private static IntPtr CurrentDesktop()
    {
        IntPtr desktop = GetThreadDesktop(GetCurrentThreadId());
        Check(desktop != IntPtr.Zero);
        return desktop;
    }

    private static string Quote(string value) => '"' + value + '"';

    private static void Check(bool success)
    {
        if (!success)
            throw new Win32Exception();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public uint Size;
        public string? Reserved, Desktop, Title;
        public uint X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        public ushort ShowWindow, ReservedSize;
        public IntPtr ReservedBytes, StandardInput, StandardOutput, StandardError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr Process, Thread;
        public uint ProcessId, ThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicJobLimits
    {
        public long ProcessUserTimeLimit, JobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinWorkingSet, MaxWorkingSet;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobLimits
    {
        public BasicJobLimits Basic;
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemory, PeakJobMemory;
    }

    private delegate bool WindowCallback(IntPtr window, IntPtr context);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetThreadDesktop(uint threadId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetUserObjectInformationW(IntPtr handle, int index, StringBuilder value,
        uint size, out uint required);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EnumDesktopWindows(IntPtr desktop, WindowCallback callback, IntPtr context);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr window, StringBuilder className, int length);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr window, StringBuilder title, int length);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateDesktopW(string desktop, IntPtr device, IntPtr deviceMode,
        uint flags, uint access, IntPtr attributes);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseDesktop(IntPtr desktop);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObjectW(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int informationClass, ref JobLimits limits, uint length);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessW(string application, StringBuilder command, IntPtr processAttributes,
        IntPtr threadAttributes, bool inheritHandles, uint creationFlags, IntPtr environment, string? currentDirectory,
        ref StartupInfo startup, out ProcessInformation process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeFileHandle process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint ResumeThread(SafeFileHandle thread);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeFileHandle handle, uint timeout);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(SafeFileHandle process, out uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(SafeFileHandle process, uint exitCode);
}
