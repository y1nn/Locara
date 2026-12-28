using System.Text.Json;
using System.Text.Json.Serialization;
using Locara.Core;

Console.OutputEncoding=System.Text.Encoding.UTF8;
if(args.Length==0||args[0] is "help" or "--help")
{
    Console.WriteLine("""
        Locara
        steam
        create <project-folder> <source-folder-or-file> [auto|generic|godot|rpgmaker|renpy|unity|unreal|gamemaker|source|creation]
        source <project-folder> <path> [--relocate]
        packages <project-folder>
        languages <project-folder>
        capabilities <project-folder>
        package <project-folder> <relative-path|--loose>
        resources <project-folder>
        inspect <project-folder> <resource>
        configure <project-folder> <resource> <rule-json-file|--auto>
        plan <project-folder> [--final]
        scan <project-folder> [--aes-key <hex-or-base64>]  (this scan only)
        aes-key <project-folder> <hex-or-base64|--clear>  (persist or remove for this source)
        files <project-folder>
        clusters <project-folder>
        advice <project-folder>
        scout <project-folder> <gemini|anthropic|deepseek|openai-compatible|azure> <model> [base-url] [--apply]
        include <project-folder> <file-path> [--human-only]
        exclude <project-folder> <file-path>
        list <project-folder> [search] [offset]
        edit <project-folder> <unit-id> <translation>
        approve <project-folder> <unit-id>
        build <project-folder> <new-output-folder> [--final]
        export-xunity <project-folder> <output-folder> [--final]
        install <project-folder> <output-folder> <game-copy-folder>
        restore <project-folder> <installation-receipt-folder> [--destination <game-copy-folder>]
          Legacy receipts require --destination and both original package manifests.
        estimate <project-folder> [--all-categories]
        translate <project-folder> <gemini|anthropic|deepseek|openai-compatible|azure> <model> [base-url] [--all-categories]
        acknowledge <project-folder>
        glossary <project-folder> <source-term> <target-term>
        To use LOCARA_API_KEY, set LOCARA_API_PROVIDER and LOCARA_API_ORIGIN
        (scheme, host and optional port) to the trusted destination for scout and translate.
        Leave LOCARA_API_KEY unset for keyless servers. Use LOCARA_ZIP_PASSWORD and LOCARA_REGION as needed.
        Translate limits default to 50,000 source characters / 100 requests. Configure
        LOCARA_MAX_CHARACTERS and LOCARA_MAX_REQUESTS to set explicit limits.
        """);return;
}
using var stop=new CancellationTokenSource();Console.CancelKeyPress+=(_,e)=>{e.Cancel=true;stop.Cancel();};
try
{
    if (args is ["steam"])
    {
        Console.WriteLine(JsonSerializer.Serialize(SteamLibrary.Discover(stop.Token)));
        return;
    }
    ValidateArguments(args);
    if(args[0]=="create")
    {
        if(args.Length<3)throw new ArgumentException("Source path required.");
        using var created=ProjectStore.Create(args[1],Path.GetFileName(Path.GetFullPath(args[1])),args[2],args.ElementAtOrDefault(3)??"auto");Console.WriteLine("Created "+created.DirectoryPath);return;
    }
    bool readOnlyCommand = args[0] is "packages" or "languages" or "capabilities" or "resources"
        or "inspect" or "plan" or "files" or "clusters" or "advice" or "list" or "estimate";
    using var project = readOnlyCommand ? ProjectStore.OpenReadOnly(args[1]) : new ProjectStore(args[1]);
    var service = new ProjectService(project);
    var password = Environment.GetEnvironmentVariable("LOCARA_ZIP_PASSWORD");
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
        case "build":Console.WriteLine(JsonSerializer.Serialize(service.Build(args.ElementAtOrDefault(2)??throw new ArgumentException("Output required."),args.Contains("--final"),password,stop.Token)));break;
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
                SessionProvider(positional) with
                {
                    MaxCharacters = int.Parse(Environment.GetEnvironmentVariable("LOCARA_MAX_CHARACTERS") ?? "50000"),
                    MaxRequests = int.Parse(Environment.GetEnvironmentVariable("LOCARA_MAX_REQUESTS") ?? "100")
                },
                new Progress<TranslationProgress>(p => Console.WriteLine($"{p.Completed}/{p.Total} {p.Message}")),
                stop.Token,
                includeExcludedCategories: includeExcluded);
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
catch(OperationCanceledException) when (stop.IsCancellationRequested){Console.Error.WriteLine("Cancelled. Saved work is retained.");Environment.ExitCode=2;}
catch(Exception ex){Console.Error.WriteLine(ProviderErrorSanitizer.SanitizeUserFacing(ex));Environment.ExitCode=1;}

static ProviderOptions SessionProvider(string[] args) =>
    ProviderCredentialScope.FromSession(
        new(args[0], args[1], "", args.ElementAtOrDefault(2), Environment.GetEnvironmentVariable("LOCARA_REGION")),
        Environment.GetEnvironmentVariable("LOCARA_API_KEY"),
        Environment.GetEnvironmentVariable("LOCARA_API_PROVIDER"),
        Environment.GetEnvironmentVariable("LOCARA_API_ORIGIN"));

// Check the complete shape before opening a project or changing its settings.
static void ValidateArguments(string[] args)
{
    static bool IsValue(string value) => !value.StartsWith("--", StringComparison.Ordinal);

    bool valid = args switch
    {
        ["create", _, var source] => IsValue(source),
        ["create", _, var source, var engine] => IsValue(source) && (engine == "auto" ||
            Engines.All.Any(profile => profile.Name.Equals(engine, StringComparison.OrdinalIgnoreCase))),
        ["packages" or "languages" or "capabilities" or "resources" or "files" or "clusters" or "advice" or "acknowledge", _] => true,
        ["source", _, _] or ["source", _, _, "--relocate"] => IsValue(args[2]),
        ["package", _, var name] => name == "--loose" || IsValue(name),
        ["inspect" or "exclude" or "approve", _, var id] => IsValue(id),
        ["configure", _, var resource, var rule] => IsValue(resource) && (rule == "--auto" || IsValue(rule)),
        ["plan" or "scan" or "estimate" or "list", _] => true,
        ["plan", _, "--final"] or ["estimate", _, "--all-categories"] => true,
        ["scan", _, "--aes-key", var key] => IsValue(key),
        ["aes-key", _, var key] => key == "--clear" || IsValue(key),
        ["include", _, _] or ["include", _, _, "--human-only"] => IsValue(args[2]),
        ["list", _, var search] => IsValue(search),
        ["list", _, var search, var offset] => IsValue(search) && int.TryParse(offset, out _),
        ["edit", _, var id, _] => IsValue(id),
        ["glossary", _, _, _] => true, // Arbitrary text can legitimately start with two dashes.
        ["install", _, var output, var copy] => IsValue(output) && IsValue(copy),
        ["build" or "export-xunity", _, _] or ["build" or "export-xunity", _, _, "--final"] => IsValue(args[2]),
        ["restore", _, var receipt] => IsValue(receipt),
        ["restore", _, var receipt, "--destination", var copy] => IsValue(receipt) && IsValue(copy),
        ["translate" or "scout", _, .. var values] => ProviderArguments(values, args[0] == "translate" ? "--all-categories" : "--apply"),
        _ => false
    };
    if (!valid || !IsValue(args[1])) throw new ArgumentException("Unknown command, option or invalid arguments. Use --help.");

    static bool ProviderArguments(string[] values, string option) =>
        values.Count(v => v == option) <= 1 && values.Count(IsValue) is 2 or 3 && values.All(v => IsValue(v) || v == option);
}
