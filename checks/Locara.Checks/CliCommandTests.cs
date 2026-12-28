using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Locara.Cli;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class CliCommandTests
{
    private static string CliDllPath()
    {
        string buildConfig = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        string cliDll = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Locara.Cli", "bin", buildConfig, "net10.0", "Locara.Cli.dll"));
        Assert.True(File.Exists(cliDll), $"Expected CLI assembly at {cliDll}");
        return cliDll;
    }

    private static string DotnetHostPath()
    {
        string runtimeRoot = Directory.GetParent(Directory.GetParent(Directory.GetParent(
            Path.GetDirectoryName(typeof(object).Assembly.Location)!)!.FullName)!.FullName)!.FullName;
        string dotnetHost = Path.Combine(runtimeRoot, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        Assert.True(File.Exists(dotnetHost), $"Expected dotnet host at {dotnetHost}");
        return dotnetHost;
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunCliAsync(
        string[] args,
        IDictionary<string, string>? env = null,
        TimeSpan? timeout = null)
    {
        var psi = new ProcessStartInfo
        {
            FileName = DotnetHostPath(),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        psi.ArgumentList.Add(CliDllPath());
        foreach (string arg in args)
            psi.ArgumentList.Add(arg);

        // Ensure ambient env vars from host never leak into CLI tests.
        foreach (string key in new[] { "LOCARA_API_KEY", "LOCARA_API_PROVIDER", "LOCARA_API_ORIGIN", "LOCARA_MAX_CHARACTERS", "LOCARA_MAX_REQUESTS", "LOCARA_TIMEOUT_SECONDS", "LOCARA_ZIP_PASSWORD" })
            psi.Environment.Remove(key);
        if (env != null)
        {
            foreach (var (k, v) in env)
                psi.Environment[k] = v;
        }

        using var proc = Process.Start(psi)!;
        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(30));
        var stdoutTask = proc.StandardOutput.ReadToEndAsync(cts.Token);
        var stderrTask = proc.StandardError.ReadToEndAsync(cts.Token);
        await proc.WaitForExitAsync(cts.Token);
        return (proc.ExitCode, await stdoutTask, await stderrTask);
    }

    [Fact]
    public async Task HelpTextIncludesEveryRegisteredEngineAndAllWave2Commands()
    {
        string parserHelp = CliParser.BuildHelpText();
        var (exitCode, cliHelp, stderr) = await RunCliAsync(["--help"]);
        Assert.Equal(CliParser.ExitOk, exitCode);
        Assert.Equal("", stderr);

        foreach (string text in new[] { parserHelp, cliHelp })
        {
            foreach (var profile in Engines.All)
                Assert.Contains(profile.Name, text, StringComparison.Ordinal);

            foreach (string cmd in new[] { "coverage", "qa-gate", "verify", "evidence", "team" })
                Assert.Contains(cmd, text, StringComparison.Ordinal);

            Assert.Contains("LOCARA_TIMEOUT_SECONDS", text, StringComparison.Ordinal);
            Assert.Contains("Exit codes:", text, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("packages", true)]
    [InlineData("languages", true)]
    [InlineData("capabilities", true)]
    [InlineData("resources", true)]
    [InlineData("inspect", true)]
    [InlineData("plan", true)]
    [InlineData("files", true)]
    [InlineData("clusters", true)]
    [InlineData("advice", true)]
    [InlineData("list", true)]
    [InlineData("estimate", true)]
    [InlineData("verify", true)]
    [InlineData("evidence", true)]
    [InlineData("coverage", true)]
    [InlineData("qa-gate", true)]
    [InlineData("create", false)]
    [InlineData("scan", false)]
    [InlineData("edit", false)]
    [InlineData("approve", false)]
    [InlineData("build", false)]
    [InlineData("translate", false)]
    [InlineData("team", false)]
    [InlineData("install", false)]
    [InlineData("restore", false)]
    [InlineData("acknowledge", false)]
    [InlineData("glossary", false)]
    public void IsReadOnlyCommandClassifiesAllCommandsAccurately(string command, bool expectedReadOnly)
    {
        Assert.Equal(expectedReadOnly, CliParser.IsReadOnlyCommand(command));
    }

    [Fact]
    public void ArgumentValidationCoversAllWave2CommandsAndRejectsInvalidShapes()
    {
        // Valid shapes
        CliParser.ValidateArguments(["verify", "proj"]);
        CliParser.ValidateArguments(["verify", "proj", "out", "--strict"]);
        CliParser.ValidateArguments(["verify", "proj", "--strict"]);
        Assert.True(CliParser.ParseVerify(["verify", "proj", "--strict"]).Strict);
        Assert.Null(CliParser.ParseVerify(["verify", "proj", "--strict"]).OutputFolder);

        CliParser.ValidateArguments(["evidence", "proj", "--deep", "--out", "report.txt", "--en"]);
        var evArgs = CliParser.ParseEvidence(["evidence", "proj", "--deep", "--out", "report.txt", "--en"]);
        Assert.Equal(ScanCoverageMode.Deep, evArgs.Mode);
        Assert.Equal("report.txt", evArgs.OutputFile);
        Assert.False(evArgs.Arabic);

        var covLoose = CliParser.ParseCoverage(["coverage", "proj", "--deep", "--package", "--loose"]);
        Assert.Equal(ScanCoverageMode.Deep, covLoose.Mode);
        Assert.Equal("", covLoose.Package);

        var covPkg = CliParser.ParseCoverage(["coverage", "proj", "--package", "sub/data.pck"]);
        Assert.Equal(ScanCoverageMode.Quick, covPkg.Mode);
        Assert.Equal("sub/data.pck", covPkg.Package);

        CliParser.ValidateArguments(["qa-gate", "proj", "--strict"]);
        Assert.True(CliParser.ParseQaGate(["qa-gate", "proj", "--strict"]).Strict);

        var teamParsed = CliParser.ParseTeam(["team", "proj", "openai-compatible", "m1", "http://127.0.0.1:8080/v1", "--mode", "fast", "--workers", "4", "--batch", "12", "--resume", "--all-categories"]);
        Assert.Equal("fast", teamParsed.Mode);
        Assert.Equal(4, teamParsed.Workers);
        Assert.Equal(12, teamParsed.BatchSize);
        Assert.True(teamParsed.Resume);
        Assert.False(teamParsed.RetryMissing);
        Assert.True(teamParsed.AllCategories);

        // Invalid shapes
        string[][] invalid =
        [
            ["verify"],
            ["verify", "--strict"],
            ["verify", "proj", "--strict", "--strict"],
            ["verify", "proj", "out1", "out2"],
            ["evidence", "proj", "--deep", "--deep"],
            ["evidence", "proj", "--ar", "--en"],
            ["evidence", "proj", "--out"],
            ["evidence", "proj", "--out", "--en"],
            ["coverage", "proj", "--package"],
            ["coverage", "proj", "--package", "--bad"],
            ["qa-gate", "proj", "--strict", "--strict"],
            ["qa-gate", "proj", "--unknown"],
            ["team", "proj", "openai-compatible"],
            ["team", "proj", "azure", "m1"],
            ["team", "proj", "openai-compatible", "m1", "--mode", "bogus"],
            ["team", "proj", "openai-compatible", "m1", "--workers", "0"],
            ["team", "proj", "openai-compatible", "m1", "--workers", "17"],
            ["team", "proj", "openai-compatible", "m1", "--batch", "0"],
            ["team", "proj", "openai-compatible", "m1", "--batch", "101"],
            ["team", "proj", "openai-compatible", "m1", "--resume", "--retry-missing"],
            ["team", "proj", "openai-compatible", "m1", "--all-categories", "--all-categories"],
            ["team", "proj", "openai-compatible", "m1", "http://127.0.0.1:1/v1", "extra"]
        ];
        foreach (var bad in invalid)
            Assert.Throws<ArgumentException>(() => CliParser.ValidateArguments(bad));
    }

    [Fact]
    public async Task EndToEndQualityLifecycleCoversCoverageQaGateVerifyEvidenceAndStrictExitCodes()
    {
        using var ws = new TempWorkspace();
        string gameDir = Directory.CreateDirectory(ws.PathOf("game")).FullName;
        string jsonPath = Path.Combine(gameDir, "ui.json");
        File.WriteAllText(jsonPath, """{"start":"Start {0}","quit":"Quit game"}""");
        string projDir = ws.PathOf("proj");
        string outputDir = ws.PathOf("out-final");
        string reportPath = ws.PathOf("evidence-en.txt");

        var create = await RunCliAsync(["create", projDir, gameDir, "generic"]);
        Assert.Equal(CliParser.ExitOk, create.ExitCode);

        var scan = await RunCliAsync(["scan", projDir]);
        Assert.Equal(CliParser.ExitOk, scan.ExitCode);

        // Coverage (quick, deep, loose)
        var covQuick = await RunCliAsync(["coverage", projDir]);
        Assert.Equal(CliParser.ExitOk, covQuick.ExitCode);
        using (var doc = JsonDocument.Parse(covQuick.StdOut))
            Assert.Equal("Quick", doc.RootElement.GetProperty("Mode").GetString());

        var covDeep = await RunCliAsync(["coverage", projDir, "--deep", "--package", "--loose"]);
        Assert.Equal(CliParser.ExitOk, covDeep.ExitCode);
        using (var doc = JsonDocument.Parse(covDeep.StdOut))
            Assert.Equal("Deep", doc.RootElement.GetProperty("Mode").GetString());

        // Pending units -> WarningsOnly (not Blocked)
        var qaWarn = await RunCliAsync(["qa-gate", projDir, "--strict"]);
        Assert.Equal(CliParser.ExitOk, qaWarn.ExitCode);
        using (var doc = JsonDocument.Parse(qaWarn.StdOut))
            Assert.Equal("WarningsOnly", doc.RootElement.GetProperty("Level").GetString());

        // Inject a token error -> Blocked -> exit 0 without --strict, exit 3 with --strict
        List<Unit> units;
        using (var store = new ProjectStore(projDir))
            units = store.Units();
        string startId = units.Single(u => u.Source.Contains("{0}")).Id;
        string quitId = units.Single(u => u.Source == "Quit game").Id;

        var badEdit = await RunCliAsync(["edit", projDir, startId, "ابدأ بدون رمز"]);
        Assert.Equal(CliParser.ExitOk, badEdit.ExitCode);

        var qaBlockedNoStrict = await RunCliAsync(["qa-gate", projDir]);
        Assert.Equal(CliParser.ExitOk, qaBlockedNoStrict.ExitCode);
        using (var doc = JsonDocument.Parse(qaBlockedNoStrict.StdOut))
            Assert.Equal("Blocked", doc.RootElement.GetProperty("Level").GetString());

        var qaBlockedStrict = await RunCliAsync(["qa-gate", projDir, "--strict"]);
        Assert.Equal(CliParser.ExitStrictFailure, qaBlockedStrict.ExitCode);

        // Fix & approve both lines, then build --final
        Assert.Equal(CliParser.ExitOk, (await RunCliAsync(["edit", projDir, startId, "ابدأ {0}"])).ExitCode);
        Assert.Equal(CliParser.ExitOk, (await RunCliAsync(["approve", projDir, startId])).ExitCode);
        Assert.Equal(CliParser.ExitOk, (await RunCliAsync(["edit", projDir, quitId, "خروج"])).ExitCode);
        Assert.Equal(CliParser.ExitOk, (await RunCliAsync(["approve", projDir, quitId])).ExitCode);

        var qaReady = await RunCliAsync(["qa-gate", projDir, "--strict"]);
        Assert.Equal(CliParser.ExitOk, qaReady.ExitCode);
        using (var doc = JsonDocument.Parse(qaReady.StdOut))
            Assert.Equal("Ready", doc.RootElement.GetProperty("Level").GetString());

        Assert.Equal(CliParser.ExitOk, (await RunCliAsync(["build", projDir, outputDir, "--final"])).ExitCode);

        // Verify fresh output with --strict -> exit 0
        var verifyClean = await RunCliAsync(["verify", projDir, "--strict"]);
        Assert.Equal(CliParser.ExitOk, verifyClean.ExitCode);
        using (var doc = JsonDocument.Parse(verifyClean.StdOut))
        {
            Assert.False(doc.RootElement.GetProperty("Stale").GetBoolean());
            Assert.Equal("Passed", doc.RootElement.GetProperty("ReadBack").GetString());
        }

        // Evidence report export -> exit 0 and refuses overwriting existing file
        var evidence = await RunCliAsync(["evidence", projDir, "--deep", "--out", reportPath, "--en"]);
        Assert.Equal(CliParser.ExitOk, evidence.ExitCode);
        Assert.True(File.Exists(reportPath));
        string reportText = File.ReadAllText(reportPath, Encoding.UTF8);
        Assert.Contains("Locara evidence report", reportText, StringComparison.Ordinal);

        var evidenceOverwrite = await RunCliAsync(["evidence", projDir, "--out", reportPath, "--en"]);
        Assert.Equal(CliParser.ExitError, evidenceOverwrite.ExitCode);

        // Tamper with output file -> verify returns 0, verify --strict returns 3
        string builtJson = Path.Combine(outputDir, "resources", "ui.json");
        File.WriteAllText(builtJson, """{"start":"corrupted","quit":"corrupted"}""");

        var verifyTamperedPlain = await RunCliAsync(["verify", projDir, outputDir]);
        Assert.Equal(CliParser.ExitOk, verifyTamperedPlain.ExitCode);
        var verifyTamperedStrict = await RunCliAsync(["verify", projDir, outputDir, "--strict"]);
        Assert.Equal(CliParser.ExitStrictFailure, verifyTamperedStrict.ExitCode);
    }

    [Fact]
    public async Task TeamCommandRunsFastModeResumesWithoutAutoApprovalAndEnforcesSafetyGuards()
    {
        using var ws = new TempWorkspace();
        string gameFile = ws.PathOf("dialog.json");
        File.WriteAllText(gameFile, """{"a":"Hello traveler","b":"Goodbye friend"}""");
        string projDir = ws.PathOf("team-proj");
        using (var store = ProjectStore.Create(projDir, "CliTeam", gameFile))
            new ProjectService(store).Scan();

        int requestCount = 0;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        string baseUrl = $"http://127.0.0.1:{port}/v1";
        using var serverCts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var serverTask = Task.Run(async () =>
        {
            while (!serverCts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(serverCts.Token); }
                catch (OperationCanceledException) { break; }
                catch (SocketException) { break; }

                using (client)
                using (var stream = client.GetStream())
                {
                    string bodyText = await ReadHttpBodyAsync(stream, serverCts.Token);
                    if (string.IsNullOrEmpty(bodyText)) continue;
                    Interlocked.Increment(ref requestCount);

                    using var reqDoc = JsonDocument.Parse(bodyText);
                    string userContent = "";
                    foreach (var msg in reqDoc.RootElement.GetProperty("messages").EnumerateArray())
                    {
                        if (msg.GetProperty("role").GetString() == "user")
                            userContent = msg.GetProperty("content").GetString() ?? "";
                    }

                    var replies = new Dictionary<string, string>(StringComparer.Ordinal);
                    using (var payloadDoc = JsonDocument.Parse(userContent))
                    {
                        if (payloadDoc.RootElement.TryGetProperty("entries", out var entries))
                        {
                            foreach (var entry in entries.EnumerateArray())
                            {
                                string id = entry.GetProperty("id").GetString()!;
                                string src = entry.GetProperty("source").GetString()!;
                                replies[id] = src.Contains("Hello") ? "مرحباً أيها المسافر" : "وداعاً يا صديقي";
                            }
                        }
                    }

                    var response = new
                    {
                        choices = new[]
                        {
                            new
                            {
                                index = 0,
                                finish_reason = "stop",
                                message = new { role = "assistant", content = JsonSerializer.Serialize(replies) }
                            }
                        },
                        usage = new { prompt_tokens = 25, completion_tokens = 12, total_tokens = 37 }
                    };
                    byte[] respBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(response));
                    string headers = $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {respBytes.Length}\r\nConnection: close\r\n\r\n";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(headers), serverCts.Token);
                    await stream.WriteAsync(respBytes, serverCts.Token);
                }
            }
        });

        try
        {
            // Run 1: request cap of 1 with batch size 1 -> saves 1 draft, pauses with 1 batch remaining
            var run1 = await RunCliAsync(
                ["team", projDir, "openai-compatible", "fixture-model", baseUrl, "--mode", "fast", "--workers", "1", "--batch", "1"],
                new Dictionary<string, string>
                {
                    ["LOCARA_MAX_REQUESTS"] = "1",
                    ["LOCARA_MAX_CHARACTERS"] = "50000"
                });
            Assert.True(run1.ExitCode == CliParser.ExitOk, $"run1 exit={run1.ExitCode} stderr={run1.StdErr} stdout={run1.StdOut}");
            using (var doc = JsonDocument.Parse(run1.StdOut))
            {
                Assert.Equal(1, doc.RootElement.GetProperty("Completed").GetInt32());
                Assert.Equal(2, doc.RootElement.GetProperty("Total").GetInt32());
                Assert.Equal(1, doc.RootElement.GetProperty("Saved").GetInt32());
            }

            // Run 2: --resume completes the remaining batch and never auto-approves drafts
            var run2 = await RunCliAsync(
                ["team", projDir, "openai-compatible", "fixture-model", baseUrl, "--mode", "fast", "--workers", "1", "--batch", "1", "--resume"],
                new Dictionary<string, string>
                {
                    ["LOCARA_MAX_REQUESTS"] = "5",
                    ["LOCARA_MAX_CHARACTERS"] = "50000"
                });
            Assert.Equal(CliParser.ExitOk, run2.ExitCode);
            using (var doc = JsonDocument.Parse(run2.StdOut))
            {
                Assert.Equal(2, doc.RootElement.GetProperty("Completed").GetInt32());
                Assert.Equal(2, doc.RootElement.GetProperty("Saved").GetInt32());
                Assert.Equal(0, doc.RootElement.GetProperty("Unknown").GetInt32());
            }

            using (var check = ProjectStore.OpenReadOnly(projDir))
            {
                var counts = check.ReviewCounts();
                Assert.Equal(0, counts["approved"]);
                Assert.Equal(2, counts["review"]);
            }

            // --retry-missing refuses cleanly when no retryable missing lines exist
            var retryNone = await RunCliAsync(
                ["team", projDir, "openai-compatible", "fixture-model", baseUrl, "--mode", "fast", "--retry-missing"]);
            Assert.Equal(CliParser.ExitError, retryNone.ExitCode);
            Assert.Contains("No eligible missing lines", retryNone.StdErr, StringComparison.Ordinal);
        }
        finally
        {
            serverCts.Cancel();
            listener.Stop();
            await serverTask;
        }
    }

    [Fact]
    public async Task TeamCommandRefusesResumeWhenUnknownDeliveryExistsWithoutSendingRequests()
    {
        using var ws = new TempWorkspace();
        string gameFile = ws.PathOf("u.json");
        File.WriteAllText(gameFile, """{"a":"One line"}""");
        string projDir = ws.PathOf("unknown-proj");
        using (var store = ProjectStore.Create(projDir, "UnknownTest", gameFile))
        {
            new ProjectService(store).Scan();
            var team = new TranslationTeam(store);
            var options = new ProviderOptions("openai-compatible", "fixture-model", "", "http://127.0.0.1:1/v1") { MaxRequests = 1 };
            var plan = team.Capture(store.Units(), options, new TeamSettings(Workers: 1, BatchSize: 1, FastMode: true));
            // Persist the run via a real Run() call whose sender simulates an interrupted request leaving in_flight=1.
            await Assert.ThrowsAsync<IOException>(() =>
                team.Run(plan, options, null, send: (_, _) => Task.FromException<string>(new IOException("simulated drop"))));
            store.Execute(
                "UPDATE team_batches SET in_flight=1 WHERE run_id=$r AND batch_id=$b",
                ("$r", plan.Id),
                ("$b", plan.Batches[0].Id));
        }

        int hits = 0;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        string baseUrl = $"http://127.0.0.1:{port}/v1";
        using var serverCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var serverTask = Task.Run(async () =>
        {
            try
            {
                using var client = await listener.AcceptTcpClientAsync(serverCts.Token);
                Interlocked.Increment(ref hits);
            }
            catch (OperationCanceledException) { }
            catch (SocketException) { }
        });

        try
        {
            var resumed = await RunCliAsync(
                ["team", projDir, "openai-compatible", "fixture-model", baseUrl, "--mode", "fast", "--resume"]);
            Assert.Equal(CliParser.ExitError, resumed.ExitCode);
            Assert.Contains("unknown delivery", resumed.StdErr, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(0, hits);
        }
        finally
        {
            serverCts.Cancel();
            listener.Stop();
            await serverTask;
        }
    }

    [Fact]
    public async Task TeamCommandSanitizesSecretsOnHttp401Failure()
    {
        const string fakeKey = "sk-fixture-secret-0123456789abcdef";
        using var ws = new TempWorkspace();
        string gameFile = ws.PathOf("s.json");
        File.WriteAllText(gameFile, """{"a":"Secret test"}""");
        string projDir = ws.PathOf("secret-proj");
        using (var store = ProjectStore.Create(projDir, "SecretTest", gameFile))
            new ProjectService(store).Scan();

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        string baseUrl = $"http://127.0.0.1:{port}/v1";
        using var serverCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var serverTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(serverCts.Token);
            using var stream = client.GetStream();
            _ = await ReadHttpBodyAsync(stream, serverCts.Token);
            string body = JsonSerializer.Serialize(new { error = new { code = "invalid_api_key", message = $"leaked {fakeKey}" } });
            byte[] bytes = Encoding.UTF8.GetBytes(body);
            string headers = $"HTTP/1.1 401 Unauthorized\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(headers), serverCts.Token);
            await stream.WriteAsync(bytes, serverCts.Token);
        });

        var result = await RunCliAsync(
            ["team", projDir, "openai-compatible", "fixture-model", baseUrl, "--mode", "fast", "--workers", "1", "--batch", "1"],
            new Dictionary<string, string>
            {
                ["LOCARA_API_KEY"] = fakeKey,
                ["LOCARA_API_PROVIDER"] = "openai-compatible",
                ["LOCARA_API_ORIGIN"] = $"http://127.0.0.1:{port}"
            });
        await serverTask;

        Assert.Equal(CliParser.ExitError, result.ExitCode);
        Assert.Contains("HTTP 401", result.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain(fakeKey, result.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain(fakeKey, result.StdOut, StringComparison.Ordinal);
    }

    private static async Task<string> ReadHttpBodyAsync(NetworkStream stream, CancellationToken cancellation)
    {
        var buffer = new byte[8192];
        var ms = new MemoryStream();
        int headerEnd = -1;
        int contentLength = -1;
        bool isChunked = false;
        while (true)
        {
            int read = await stream.ReadAsync(buffer, cancellation);
            if (read == 0) break;
            ms.Write(buffer, 0, read);
            byte[] data = ms.ToArray();
            if (headerEnd < 0)
            {
                headerEnd = FindHeaderTerminator(data);
                if (headerEnd >= 0)
                {
                    string headerText = Encoding.ASCII.GetString(data, 0, headerEnd);
                    foreach (string line in headerText.Split("\r\n"))
                    {
                        if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                            contentLength = int.Parse(line["Content-Length:".Length..].Trim());
                        else if (line.StartsWith("Transfer-Encoding:", StringComparison.OrdinalIgnoreCase)
                            && line.Contains("chunked", StringComparison.OrdinalIgnoreCase))
                            isChunked = true;
                    }
                    if (!isChunked && contentLength <= 0) return "";
                }
            }
            if (headerEnd < 0) continue;
            int bodyOffset = headerEnd + 4;
            if (isChunked && TryDecodeChunked(data, bodyOffset, out string chunkedBody))
                return chunkedBody;
            if (!isChunked && contentLength >= 0 && data.Length >= bodyOffset + contentLength)
                return Encoding.UTF8.GetString(data, bodyOffset, contentLength);
        }
        return "";
    }

    private static bool TryDecodeChunked(byte[] data, int offset, out string body)
    {
        body = "";
        var decoded = new MemoryStream();
        int pos = offset;
        while (true)
        {
            int lineEnd = FindCrlf(data, pos);
            if (lineEnd < 0) return false;
            string sizeHex = Encoding.ASCII.GetString(data, pos, lineEnd - pos).Split(';')[0].Trim();
            if (!int.TryParse(sizeHex, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out int chunkSize))
                return false;
            pos = lineEnd + 2;
            if (chunkSize == 0)
            {
                if (data.Length < pos + 2) return false;
                body = Encoding.UTF8.GetString(decoded.ToArray());
                return true;
            }
            if (data.Length < pos + chunkSize + 2) return false;
            decoded.Write(data, pos, chunkSize);
            pos += chunkSize + 2;
        }
    }

    private static int FindCrlf(byte[] data, int start)
    {
        for (int i = start; i <= data.Length - 2; i++)
        {
            if (data[i] == '\r' && data[i + 1] == '\n')
                return i;
        }
        return -1;
    }

    private static int FindHeaderTerminator(byte[] data)
    {
        for (int i = 0; i <= data.Length - 4; i++)
        {
            if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n')
                return i;
        }
        return -1;
    }
}
