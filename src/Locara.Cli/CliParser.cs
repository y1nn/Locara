using Locara.Core;

namespace Locara.Cli;

internal sealed record VerifyArgs(string ProjectFolder, string? OutputFolder, bool Strict);
internal sealed record EvidenceArgs(string ProjectFolder, ScanCoverageMode Mode, string? OutputFile, bool Arabic);
internal sealed record CoverageArgs(string ProjectFolder, ScanCoverageMode Mode, string? Package);
internal sealed record QaGateArgs(string ProjectFolder, bool Strict);
internal sealed record TeamArgs(
    string ProjectFolder,
    string Provider,
    string Model,
    string? BaseUrl,
    string Mode,
    int? Workers,
    int? BatchSize,
    bool Resume,
    bool RetryMissing,
    bool AllCategories);

internal static class CliParser
{
    public const int ExitOk = 0;
    public const int ExitError = 1;
    public const int ExitCancelled = 2;
    public const int ExitStrictFailure = 3;

    public static string BuildHelpText()
    {
        string engines = string.Join('|', Engines.All.Select(profile => profile.Name));
        return $"""
            Locara
            steam
            create <project-folder> <source-folder-or-file> [auto|{engines}]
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
            coverage <project-folder> [--deep] [--package <relative-path|--loose>]
            qa-gate <project-folder> [--strict]
            scout <project-folder> <gemini|anthropic|deepseek|openai-compatible|azure> <model> [base-url] [--apply]
            include <project-folder> <file-path> [--human-only]
            exclude <project-folder> <file-path>
            list <project-folder> [search] [offset]
            edit <project-folder> <unit-id> <translation>
            approve <project-folder> <unit-id>
            build <project-folder> <new-output-folder> [--final]
            verify <project-folder> [output-folder] [--strict]
            evidence <project-folder> [--deep] [--out <report-file>] [--ar|--en]
            export-xunity <project-folder> <output-folder> [--final]
            install <project-folder> <output-folder> <game-copy-folder>
            restore <project-folder> <installation-receipt-folder> [--destination <game-copy-folder>]
              Legacy receipts require --destination and both original package manifests.
            estimate <project-folder> [--all-categories]
            translate <project-folder> <gemini|anthropic|deepseek|openai-compatible|azure> <model> [base-url] [--all-categories]
            team <project-folder> <gemini|anthropic|deepseek|openai-compatible|azure> <model> [base-url] [--mode fast|smart|team] [--workers <1-16>] [--batch <1-100>] [--resume|--retry-missing] [--all-categories]
            acknowledge <project-folder>
            glossary <project-folder> <source-term> <target-term>
            To use LOCARA_API_KEY, set LOCARA_API_PROVIDER and LOCARA_API_ORIGIN
            (scheme, host and optional port) to the trusted destination for scout, translate and team.
            Leave LOCARA_API_KEY unset for keyless servers. Use LOCARA_ZIP_PASSWORD and LOCARA_REGION as needed.
            Translate and team limits default to 50,000 source characters / 100 requests. Configure
            LOCARA_MAX_CHARACTERS, LOCARA_MAX_REQUESTS and LOCARA_TIMEOUT_SECONDS as needed.
            Exit codes: 0 ok, 1 error, 2 cancelled, 3 strict check failed (qa-gate/verify --strict).
            """;
    }

    public static bool IsReadOnlyCommand(string command) =>
        command is "packages" or "languages" or "capabilities" or "resources"
            or "inspect" or "plan" or "files" or "clusters" or "advice" or "list" or "estimate"
            or "verify" or "evidence" or "coverage" or "qa-gate";

    public static bool IsStrictFailure(PreBuildQaReport report) =>
        report.Level == QaReadinessLevel.Blocked;

    public static bool IsStrictFailure(OutputVerification verification) =>
        verification.Stale
        || verification.Build == OutputCheck.Failed
        || verification.Paths == OutputCheck.Failed
        || verification.ReadBack == OutputCheck.Failed
        || verification.ApprovedIds == OutputCheck.Failed
        || verification.Encoding == OutputCheck.Failed
        || verification.Fonts == OutputCheck.Failed
        || verification.MixedDirection == OutputCheck.Failed
        || verification.Conflicts == OutputCheck.Failed
        || verification.Installation == OutputCheck.Failed
        || verification.Rollback == OutputCheck.Failed
        || verification.Restoration == OutputCheck.Failed;

    // Check the complete shape before opening a project or changing its settings.
    public static void ValidateArguments(string[] args)
    {
        if (args.Length < 2 || !IsValue(args[1]))
            throw new ArgumentException("Unknown command, option or invalid arguments. Use --help.");

        switch (args[0])
        {
            case "verify":
                _ = ParseVerify(args);
                return;
            case "evidence":
                _ = ParseEvidence(args);
                return;
            case "coverage":
                _ = ParseCoverage(args);
                return;
            case "qa-gate":
                _ = ParseQaGate(args);
                return;
            case "team":
                _ = ParseTeam(args);
                return;
        }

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
        if (!valid) throw new ArgumentException("Unknown command, option or invalid arguments. Use --help.");
    }

    public static VerifyArgs ParseVerify(string[] args)
    {
        if (args.Length < 2 || args[0] != "verify" || !IsValue(args[1]))
            throw new ArgumentException("verify <project-folder> [output-folder] [--strict]");
        string? outputFolder = null;
        bool strict = false;
        for (int i = 2; i < args.Length; i++)
        {
            string token = args[i];
            if (token == "--strict")
            {
                if (strict) throw new ArgumentException("Duplicate --strict option.");
                strict = true;
            }
            else if (IsValue(token) && outputFolder == null)
            {
                outputFolder = token;
            }
            else
            {
                throw new ArgumentException("verify <project-folder> [output-folder] [--strict]");
            }
        }
        return new(args[1], outputFolder, strict);
    }

    public static EvidenceArgs ParseEvidence(string[] args)
    {
        if (args.Length < 2 || args[0] != "evidence" || !IsValue(args[1]))
            throw new ArgumentException("evidence <project-folder> [--deep] [--out <report-file>] [--ar|--en]");
        bool deep = false;
        string? outputFile = null;
        bool? arabic = null;
        for (int i = 2; i < args.Length; i++)
        {
            string token = args[i];
            if (token == "--deep")
            {
                if (deep) throw new ArgumentException("Duplicate --deep option.");
                deep = true;
            }
            else if (token == "--out")
            {
                if (outputFile != null || i + 1 >= args.Length || !IsValue(args[i + 1]))
                    throw new ArgumentException("evidence <project-folder> [--deep] [--out <report-file>] [--ar|--en]");
                outputFile = args[++i];
            }
            else if (token is "--ar" or "--en")
            {
                if (arabic != null) throw new ArgumentException("Specify at most one of --ar or --en.");
                arabic = token == "--ar";
            }
            else
            {
                throw new ArgumentException("evidence <project-folder> [--deep] [--out <report-file>] [--ar|--en]");
            }
        }
        return new(args[1], deep ? ScanCoverageMode.Deep : ScanCoverageMode.Quick, outputFile, arabic ?? true);
    }

    public static CoverageArgs ParseCoverage(string[] args)
    {
        if (args.Length < 2 || args[0] != "coverage" || !IsValue(args[1]))
            throw new ArgumentException("coverage <project-folder> [--deep] [--package <relative-path|--loose>]");
        bool deep = false;
        string? package = null;
        bool hasPackage = false;
        for (int i = 2; i < args.Length; i++)
        {
            string token = args[i];
            if (token == "--deep")
            {
                if (deep) throw new ArgumentException("Duplicate --deep option.");
                deep = true;
            }
            else if (token == "--package")
            {
                if (hasPackage || i + 1 >= args.Length)
                    throw new ArgumentException("coverage <project-folder> [--deep] [--package <relative-path|--loose>]");
                string raw = args[++i];
                if (raw != "--loose" && !IsValue(raw))
                    throw new ArgumentException("coverage <project-folder> [--deep] [--package <relative-path|--loose>]");
                package = raw == "--loose" ? "" : raw;
                hasPackage = true;
            }
            else
            {
                throw new ArgumentException("coverage <project-folder> [--deep] [--package <relative-path|--loose>]");
            }
        }
        return new(args[1], deep ? ScanCoverageMode.Deep : ScanCoverageMode.Quick, package);
    }

    public static QaGateArgs ParseQaGate(string[] args)
    {
        if (args.Length < 2 || args[0] != "qa-gate" || !IsValue(args[1]))
            throw new ArgumentException("qa-gate <project-folder> [--strict]");
        bool strict = false;
        for (int i = 2; i < args.Length; i++)
        {
            if (args[i] == "--strict" && !strict) strict = true;
            else throw new ArgumentException("qa-gate <project-folder> [--strict]");
        }
        return new(args[1], strict);
    }

    public static TeamArgs ParseTeam(string[] args)
    {
        const string usage = "team <project-folder> <provider> <model> [base-url] [--mode fast|smart|team] [--workers <1-16>] [--batch <1-100>] [--resume|--retry-missing] [--all-categories]";
        if (args.Length < 4 || args[0] != "team" || !IsValue(args[1]))
            throw new ArgumentException(usage);

        var positional = new List<string>(3);
        string? mode = null;
        int? workers = null;
        int? batch = null;
        bool resume = false;
        bool retryMissing = false;
        bool allCategories = false;

        for (int i = 2; i < args.Length; i++)
        {
            string token = args[i];
            if (token == "--mode")
            {
                if (mode != null || i + 1 >= args.Length || !IsValue(args[i + 1]))
                    throw new ArgumentException(usage);
                string value = args[++i].Trim().ToLowerInvariant();
                if (value is not ("fast" or "smart" or "team"))
                    throw new ArgumentException("Invalid --mode value. Choose fast, smart or team.");
                mode = value;
            }
            else if (token == "--workers")
            {
                if (workers != null || i + 1 >= args.Length || !int.TryParse(args[i + 1], out int parsed) || parsed is < 1 or > 16)
                    throw new ArgumentException("Invalid --workers value. Provide an integer from 1 to 16.");
                workers = parsed;
                i++;
            }
            else if (token == "--batch")
            {
                if (batch != null || i + 1 >= args.Length || !int.TryParse(args[i + 1], out int parsed) || parsed is < 1 or > 100)
                    throw new ArgumentException("Invalid --batch value. Provide an integer from 1 to 100.");
                batch = parsed;
                i++;
            }
            else if (token == "--resume")
            {
                if (resume || retryMissing) throw new ArgumentException("Specify at most one of --resume or --retry-missing.");
                resume = true;
            }
            else if (token == "--retry-missing")
            {
                if (retryMissing || resume) throw new ArgumentException("Specify at most one of --resume or --retry-missing.");
                retryMissing = true;
            }
            else if (token == "--all-categories")
            {
                if (allCategories) throw new ArgumentException("Duplicate --all-categories option.");
                allCategories = true;
            }
            else if (IsValue(token))
            {
                positional.Add(token);
            }
            else
            {
                throw new ArgumentException(usage);
            }
        }

        if (positional.Count is < 2 or > 3)
            throw new ArgumentException(usage);
        if (string.Equals(positional[0], "azure", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Team command requires a non-Azure provider profile.");

        return new(
            args[1],
            positional[0],
            positional[1],
            positional.Count == 3 ? positional[2] : null,
            mode ?? "smart",
            workers,
            batch,
            resume,
            retryMissing,
            allCategories);
    }

    private static bool IsValue(string value) => !string.IsNullOrEmpty(value) && !value.StartsWith("--", StringComparison.Ordinal);

    private static bool ProviderArguments(string[] values, string option) =>
        values.Count(v => v == option) <= 1 && values.Count(IsValue) is 2 or 3 && values.All(v => IsValue(v) || v == option);
}
