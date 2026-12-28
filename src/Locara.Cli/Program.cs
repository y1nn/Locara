using System.Text.Json;
using System.Text.Json.Serialization;
using Locara.Cli;
using Locara.Core;

Console.OutputEncoding = System.Text.Encoding.UTF8;
if (args.Length == 0 || args[0] is "help" or "--help")
{
    Console.WriteLine(CliParser.BuildHelpText());
    return;
}
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
var enumJsonOptions = new JsonSerializerOptions
{
    WriteIndented = true,
    Converters = { new JsonStringEnumConverter() }
};
try
{
    if (args is ["steam"])
    {
        Console.WriteLine(JsonSerializer.Serialize(SteamLibrary.Discover(stop.Token)));
        return;
    }
    CliParser.ValidateArguments(args);
    if (args[0] == "create")
    {
        if (args.Length < 3) throw new ArgumentException("Source path required.");
        using var created = ProjectStore.Create(args[1], Path.GetFileName(Path.GetFullPath(args[1])), args[2], args.ElementAtOrDefault(3) ?? "auto");
        Console.WriteLine("Created " + created.DirectoryPath);
        return;
    }
    var password = Environment.GetEnvironmentVariable("LOCARA_ZIP_PASSWORD");
    if (args[0] == "evidence")
    {
        var parsed = CliParser.ParseEvidence(args);
        var evidence = ProjectEvidence.Capture(parsed.ProjectFolder, parsed.Mode, password, stop.Token);
        if (parsed.OutputFile != null)
            ProjectEvidence.WriteReportFile(parsed.OutputFile, evidence.Render(parsed.Arabic));
        Console.WriteLine(JsonSerializer.Serialize(evidence, enumJsonOptions));
        return;
    }
    using var project = CliParser.IsReadOnlyCommand(args[0]) ? ProjectStore.OpenReadOnly(args[1]) : new ProjectStore(args[1]);
    var service = new ProjectService(project);
    switch(args[0])
    {
        case "source":
            if (args.Length is not (3 or 4) || (args.Length == 4 && args[3] != "--relocate"))
                throw new ArgumentException("source <project-folder> <path> [--relocate]");
            project.ChangeSource(args[2], args.Length == 4);
            Console.WriteLine("Source selected. Scan before building.");
            break;
        case "packages": Console.WriteLine(JsonSerializer.Serialize(service.DiscoverPackages(password, stop.Token))); break;
        case "languages": Console.WriteLine(JsonSerializer.Serialize(service.Languages(stop.Token))); break;
        case "capabilities":
            var options = new JsonSerializerOptions { Converters = { new JsonStringEnumConverter<GameLaunch>() } };
            Console.WriteLine(JsonSerializer.Serialize(service.Capabilities(password, stop.Token), options));
            break;
        case "package":
            if (args.Length != 3) throw new ArgumentException("Select a relative package path or --loose.");
            service.SelectPackage(args[2] == "--loose" ? null : args[2]);
            break;
        case "resources": Console.WriteLine(JsonSerializer.Serialize(service.ListConfigurableResources(password, stop.Token))); break;
        case "inspect":
            if (args.Length != 3) throw new ArgumentException("Resource path required.");
            Console.WriteLine(JsonSerializer.Serialize(service.InspectResource(args[2], password, stop.Token)));
            break;
        case "configure":
            if (args.Length != 4) throw new ArgumentException("Resource path and rule JSON file or --auto required.");
            service.ConfigureResource(args[2], args[3] == "--auto" ? null :
                JsonSerializer.Deserialize<ExtractionRule>(File.ReadAllText(args[3]))
                ?? throw new ArgumentException("Invalid extraction rule."));
            break;
        case "plan": Console.WriteLine(JsonSerializer.Serialize(service.Preview(args.Contains("--final"), password, stop.Token))); break;
        case "aes-key":
        {
            if (args.Length != 3) throw new ArgumentException("aes-key <project-folder> <hex-or-base64|--clear>  (persist or remove for this source)");
            string rawKey = args[2] == "--clear" ? "" : args[2].Trim();
            if (rawKey.Length > 0 && !ProjectSettings.IsValidUnrealAesKey(rawKey))
                throw new ArgumentException("Invalid AES-256 key. Provide 64 hex chars (0x...) or 32-byte Base64.");
            new ProjectSettings(project).UnrealAesKey = rawKey;
            Console.WriteLine(rawKey.Length == 0 ? "Unreal AES key cleared." : "Unreal AES key saved.");
            break;
        }
        case "scan":
        {
            int aesIdx = Array.IndexOf(args, "--aes-key");
            if (aesIdx >= 0)
            {
                if (aesIdx + 1 >= args.Length || !ProjectSettings.IsValidUnrealAesKey(args[aesIdx + 1]))
                    throw new ArgumentException("Invalid --aes-key value. Provide 64 hex chars (0x...) or 32-byte Base64.");
                new ProjectSettings(project).SetUnrealAesKeyForSession(args[aesIdx + 1]);
            }
            Console.WriteLine(JsonSerializer.Serialize(service.Scan(password, stop.Token)));
            break;
        }
        case "files":
            var fileOpts = new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter<FileQualityVerdict>() } };
            Console.WriteLine(JsonSerializer.Serialize(service.ScannedFiles(), fileOpts));
            break;
        case "clusters":
            var clusterOpts = new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter<FileQualityVerdict>(), new JsonStringEnumConverter<FieldSemanticHint>() } };
            Console.WriteLine(JsonSerializer.Serialize(service.BuildSchemaClusters(), clusterOpts));
            break;
        case "advice":
            Console.WriteLine(JsonSerializer.Serialize(service.AnalyzeDeployment(password, stop.Token), new JsonSerializerOptions { WriteIndented = true }));
            break;
        case "coverage":
        {
            var parsed = CliParser.ParseCoverage(args);
            var report = service.InspectScanCoverage(parsed.Mode, stop.Token, parsed.Package);
            Console.WriteLine(JsonSerializer.Serialize(report, enumJsonOptions));
            break;
        }
        case "qa-gate":
        {
            var parsed = CliParser.ParseQaGate(args);
            var report = PreBuildQaGate.Evaluate(project);
            Console.WriteLine(JsonSerializer.Serialize(report, enumJsonOptions));
            if (parsed.Strict && CliParser.IsStrictFailure(report))
                Environment.ExitCode = CliParser.ExitStrictFailure;
            break;
        }
        case "verify":
        {
            var parsed = CliParser.ParseVerify(args);
            string outputFolder = parsed.OutputFolder ?? project.LastOutput;
            if (string.IsNullOrWhiteSpace(outputFolder))
                throw new InvalidOperationException("No output folder specified and no recorded last output exists.");
            var verification = service.VerifyOutput(outputFolder, password, stop.Token);
            Console.WriteLine(JsonSerializer.Serialize(verification, enumJsonOptions));
            if (parsed.Strict && CliParser.IsStrictFailure(verification))
                Environment.ExitCode = CliParser.ExitStrictFailure;
            break;
        }
        case "scout":
        {
            string[] positional = args.Skip(2).Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToArray();
            if (positional.Length < 2) throw new ArgumentException("scout <project-folder> <provider> <model> [base-url] [--apply]");
            bool applyScout = args.Contains("--apply");
            var scoutOpts = SessionProvider(positional);
            var scoutPlan = await LocalizationScout.AnalyzeAsync(project, scoutOpts, stop.Token);
            if (applyScout && scoutPlan.Recommendations.Count > 0)
            {
                var applied = service.ApplyScoutPlan(scoutPlan, null, password, stop.Token);
                Console.WriteLine(JsonSerializer.Serialize(new { plan = scoutPlan, applied }, new JsonSerializerOptions { WriteIndented = true }));
            }
            else
            {
                Console.WriteLine(JsonSerializer.Serialize(scoutPlan, new JsonSerializerOptions { WriteIndented = true }));
            }
            break;
        }
        case "include":
        case "exclude":
            if (args.Length < 3 || args.Length > 4) throw new ArgumentException($"{args[0]} <project-folder> <file-path> [--human-only]");
            bool humanOnly = args[0] == "include" && args.Contains("--human-only");
            service.SetFileIncluded(args[2], args[0] == "include", humanOnly, password);
            Console.WriteLine($"{(args[0] == "include" ? (humanOnly ? "Included (human-only)" : "Included") : "Excluded")} {args[2]}");
            break;
        case "list":Console.WriteLine(JsonSerializer.Serialize(project.Units(args.ElementAtOrDefault(2)??"",int.Parse(args.ElementAtOrDefault(3)??"0")),new JsonSerializerOptions{WriteIndented=true}));break;
        case "edit":case "approve":
            var unit = project.FindUnit(args[2]);
            if (args[0] == "edit") unit.Target = args[3];
            project.Save(unit, args[0] == "approve");
            Console.WriteLine(unit.Status + " " + unit.Warning);
            break;
        case "build":
        {
            var built = service.Build(args.ElementAtOrDefault(2) ?? throw new ArgumentException("Output required."), args.Contains("--final"), password, stop.Token);
            project.LastOutput = built.Directory;
            Console.WriteLine(JsonSerializer.Serialize(built));
            break;
        }
        case "export-xunity":
            Console.WriteLine(JsonSerializer.Serialize(service.ExportXUnityAutoTranslator(args.ElementAtOrDefault(2)??throw new ArgumentException("Output required."),args.Contains("--final"))));break;
        case "install":
            if(args.Length!=4)throw new ArgumentException("Output directory and game copy required.");
            Console.WriteLine(JsonSerializer.Serialize(PackageInstaller.Install(project,args[2],args[3],stop.Token)));break;
        case "restore":
            Console.WriteLine($"Restored {PackageInstaller.RestoreCopy(project,args[2],args.ElementAtOrDefault(4),stop.Token)} files.");break;
        case "estimate":
        {
            bool includeExcluded = args.Skip(2).Contains("--all-categories", StringComparer.Ordinal);
            if (args.Skip(2).Any(a => a != "--all-categories"))
                throw new ArgumentException("estimate <project-folder> [--all-categories]");
            var e = new TranslationRunner(project).Estimate(includeExcluded);
            Console.WriteLine($"{e.Units} units / {e.Characters} source characters. Provider pricing depends on model and token usage.");
            break;
        }
        case "translate":
        {
            bool includeExcluded = args.Skip(2).Contains("--all-categories", StringComparer.Ordinal);
            if (args.Skip(2).Any(a => a.StartsWith("--", StringComparison.Ordinal) && a != "--all-categories"))
                throw new ArgumentException("translate <project-folder> <provider> <model> [base-url] [--all-categories]");
            string[] positional = args.Skip(2).Where(a => a != "--all-categories").ToArray();
            if (positional.Length < 2 || positional.Length > 3)
                throw new ArgumentException("Provider and model required.");
            await new TranslationRunner(project).Run(
                WithLimits(SessionProvider(positional)),
                new Progress<TranslationProgress>(p => Console.WriteLine($"{p.Completed}/{p.Total} {p.Message}")),
                stop.Token,
                includeExcludedCategories: includeExcluded);
            break;
        }
        case "team":
        {
            var parsed = CliParser.ParseTeam(args);
            string[] positional = parsed.BaseUrl == null
                ? [parsed.Provider, parsed.Model]
                : [parsed.Provider, parsed.Model, parsed.BaseUrl];
            var providerOptions = WithLimits(SessionProvider(positional));
            var team = new TranslationTeam(project);
            bool fastMode = parsed.Mode == "fast";
            bool smartReview = parsed.Mode == "smart";
            var baseSettings = team.Settings;
            var effectiveSettings = baseSettings with
            {
                FastMode = fastMode,
                SmartReview = smartReview,
                ReviewDrafts = false,
                IncludeApproved = false,
                Workers = parsed.Workers ?? (baseSettings.Workers > 0 ? baseSettings.Workers : 2),
                BatchSize = parsed.BatchSize ?? (baseSettings.BatchSize > 0 ? baseSettings.BatchSize : 15)
            };
            var progress = new Progress<TeamProgress>(p =>
            {
                string detail = p.Activity?.Stage is { Length: > 0 } stage ? $" [{stage}]" : "";
                Console.Error.WriteLine($"{p.Completed}/{p.Total} saved={p.Saved} unknown={p.Unknown}{detail}");
            });

            TeamProgress result;
            if (parsed.Resume || parsed.RetryMissing)
            {
                var plan = team.Latest ?? throw new InvalidOperationException("No saved team session found to resume.");
                var current = team.Summary(plan);
                if (current.Unknown > 0)
                    throw new InvalidOperationException("Saved team session has interrupted requests with unknown delivery. Check provider usage before acknowledging.");
                if (parsed.RetryMissing && current.Outcome is not { Retryable: > 0 })
                    throw new InvalidOperationException("No eligible missing lines are safe to retry.");
                result = await team.Run(
                    plan,
                    providerOptions,
                    progress,
                    stop.Token,
                    approveReviewed: false,
                    overrideWorkers: effectiveSettings.Workers,
                    overrideFastMode: effectiveSettings.FastMode && !plan.Settings.ReviewDrafts,
                    overrideSettings: effectiveSettings,
                    retryMissing: parsed.RetryMissing);
            }
            else
            {
                var units = new TranslationRunner(project).ResolveProjectPendingUnits(includeExcludedCategories: parsed.AllCategories);
                if (units.Count == 0)
                {
                    result = new TeamProgress(0, 0, 0, 0, new TranslationUsage(0, 0));
                }
                else
                {
                    var plan = team.Capture(units, providerOptions, effectiveSettings);
                    result = await team.Run(plan, providerOptions, progress, stop.Token, approveReviewed: false);
                }
            }
            Console.WriteLine(JsonSerializer.Serialize(result, enumJsonOptions));
            break;
        }
        case "acknowledge":new TranslationRunner(project).AcknowledgeAttempts();Console.WriteLine("Unresolved attempts acknowledged. Pending units can be requested again.");break;
        case "glossary":
            if (args.Length != 4) throw new ArgumentException("Source term and target term required.");
            project.Glossary(args[2], args[3]);
            break;
        default:throw new ArgumentException("Unknown command. Use --help.");
    }
}
catch (OperationCanceledException) when (stop.IsCancellationRequested)
{
    Console.Error.WriteLine("Cancelled. Saved work is retained.");
    Environment.ExitCode = CliParser.ExitCancelled;
}
catch (Exception ex)
{
    Console.Error.WriteLine(ProviderErrorSanitizer.SanitizeUserFacing(ex));
    Environment.ExitCode = CliParser.ExitError;
}

static ProviderOptions SessionProvider(string[] args) =>
    ProviderCredentialScope.FromSession(
        new(args[0], args[1], "", args.ElementAtOrDefault(2), Environment.GetEnvironmentVariable("LOCARA_REGION")),
        Environment.GetEnvironmentVariable("LOCARA_API_KEY"),
        Environment.GetEnvironmentVariable("LOCARA_API_PROVIDER"),
        Environment.GetEnvironmentVariable("LOCARA_API_ORIGIN"));

static ProviderOptions WithLimits(ProviderOptions options)
{
    int maxChars = int.Parse(Environment.GetEnvironmentVariable("LOCARA_MAX_CHARACTERS") ?? "50000");
    int maxReqs = int.Parse(Environment.GetEnvironmentVariable("LOCARA_MAX_REQUESTS") ?? "100");
    string? rawTimeout = Environment.GetEnvironmentVariable("LOCARA_TIMEOUT_SECONDS");
    int timeout = string.IsNullOrWhiteSpace(rawTimeout) ? options.TimeoutSeconds : int.Parse(rawTimeout);
    return options with { MaxCharacters = maxChars, MaxRequests = maxReqs, TimeoutSeconds = timeout };
}
