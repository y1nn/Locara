using System.Diagnostics;
using System.Text.Json;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class AgentPackValidationTests
{
    [Fact]
    public void StrictPackChecksTokensMarkupAndWarningsBeforeApply()
    {
        using var ws = new TempWorkspace();
        string source = Directory.CreateDirectory(ws.PathOf("game")).FullName;
        File.WriteAllText(Path.Combine(source, "strings.json"), JsonSerializer.Serialize(new
        {
            label = "<Bold><Accent>Save {player}</></>"
        }));
        using var store = ProjectStore.Create(ws.PathOf("project"), "Synthetic Pack", source, "generic");
        new ProjectService(store).Scan();
        var pack = ChatBridge.ExportAgentPack(store, ws.PathOf("pack"));
        using var batch = JsonDocument.Parse(File.ReadAllText(Assert.Single(pack.BatchFiles)));
        var entry = Assert.Single(batch.RootElement.GetProperty("entries").EnumerateArray());
        string id = entry.GetProperty("id").GetString()!;
        string masked = entry.GetProperty("text").GetString()!;
        string replyPath = Path.Combine(pack.OutputDirectory, "translated", "batch-001.json");
        var instructions = File.ReadAllText(Path.Combine(pack.OutputDirectory, "INSTRUCTIONS.md"));
        Assert.Contains("Work sequentially in this session", instructions);
        Assert.Contains("Do not spawn subagents", instructions);
        Assert.Contains("python -I validate.py", instructions);

        void Reply(string replyId, string target) =>
            File.WriteAllText(replyPath, JsonSerializer.Serialize(new Dictionary<string, string> { [replyId] = target }));

        string valid = masked.Replace("Save", "حفظ", StringComparison.Ordinal);
        CheckPython(pack.OutputDirectory, 1, "batch-001.json");
        Reply("1", valid);
        Assert.NotEmpty(ChatBridge.PreviewAgentPackImport(store, pack.OutputDirectory).ParseErrors);
        CheckPython(pack.OutputDirectory, 1, "unknown id");
        File.WriteAllText(replyPath, "{" + JsonSerializer.Serialize(id) + ": \"one\"," +
            JsonSerializer.Serialize(id) + ": \"two\"}");
        Assert.NotEmpty(ChatBridge.PreviewAgentPackImport(store, pack.OutputDirectory).ParseErrors);
        CheckPython(pack.OutputDirectory, 1, "duplicate key");

        Reply(id, valid + "__LOCARA_2__");
        Assert.Equal(1, ChatBridge.PreviewAgentPackImport(store, pack.OutputDirectory).TokenErrorCount);
        CheckPython(pack.OutputDirectory, 1, "protected tokens differ");
        Reply(id, valid.Replace("__LOCARA_0____LOCARA_1__", "__LOCARA_1____LOCARA_0__", StringComparison.Ordinal));
        Assert.Equal(1, ChatBridge.PreviewAgentPackImport(store, pack.OutputDirectory).TokenErrorCount);
        CheckPython(pack.OutputDirectory, 1, "reordered markup");

        Reply(id, valid.Replace("حفظ", "ترجمة طويلة للغاية\nتتضمن سطراً يدوياً", StringComparison.Ordinal));
        var preview = ChatBridge.PreviewAgentPackImport(store, pack.OutputDirectory);
        Assert.Equal(1, preview.ReadyCount);
        Assert.Equal(1, preview.LengthWarningCount);
        CheckPython(pack.OutputDirectory, 0, "manual line break", "maxChars");

        Reply(id, valid);
        CheckPython(pack.OutputDirectory, 0, "0 errors, 0 warnings");
        Assert.Equal(1, ChatBridge.ApplyAgentPack(store,
            ChatBridge.PreviewAgentPackImport(store, pack.OutputDirectory)).AppliedCount);
        Assert.Equal(0, ChatBridge.PreviewAgentPackImport(store, pack.OutputDirectory).ReadyCount);
    }

    [Fact]
    public void StrictPackDetectsMisroutedRepliesAndPreservesPartialResume()
    {
        using var ws = new TempWorkspace();
        string source = Directory.CreateDirectory(ws.PathOf("game")).FullName;
        var strings = Enumerable.Range(1, 21).ToDictionary(n => $"key{n:00}", n => $"Welcome to level {n}");
        File.WriteAllText(Path.Combine(source, "strings.json"), JsonSerializer.Serialize(strings));
        using var store = ProjectStore.Create(ws.PathOf("project"), "Synthetic Pack", source, "generic");
        new ProjectService(store).Scan();
        var pack = ChatBridge.ExportAgentPack(store, ws.PathOf("pack"), batchSize: 20);
        Assert.Equal(2, pack.BatchCount);

        var replies = pack.BatchFiles.Select(file =>
        {
            using var batch = JsonDocument.Parse(File.ReadAllText(file));
            return batch.RootElement.GetProperty("entries").EnumerateArray()
                .ToDictionary(e => e.GetProperty("id").GetString()!, _ => "مرحباً");
        }).ToArray();

        string ReplyPath(int index) => Path.Combine(pack.OutputDirectory, "translated", $"batch-{index + 1:000}.json");
        File.WriteAllText(ReplyPath(0), JsonSerializer.Serialize(replies[1]));
        File.WriteAllText(ReplyPath(1), JsonSerializer.Serialize(replies[0]));
        var misrouted = ChatBridge.PreviewAgentPackImport(store, pack.OutputDirectory);
        Assert.Equal(2, misrouted.ParseErrors.Count);
        Assert.Equal(0, misrouted.ReadyCount);
        CheckPython(pack.OutputDirectory, 1, "unknown id", "missing id");

        File.WriteAllText(ReplyPath(0), JsonSerializer.Serialize(replies[0].Take(1).ToDictionary()));
        File.WriteAllText(ReplyPath(1), JsonSerializer.Serialize(replies[1]));
        var partial = ChatBridge.PreviewAgentPackImport(store, pack.OutputDirectory);
        Assert.Equal(19, partial.MissingEntryCount);
        Assert.Equal(2, ChatBridge.ApplyAgentPack(store, partial).AppliedCount);
        CheckPython(pack.OutputDirectory, 1, "missing id");

        File.WriteAllText(ReplyPath(0), JsonSerializer.Serialize(replies[0]));
        CheckPython(pack.OutputDirectory, 0, "0 errors, 0 warnings");
        var resumed = ChatBridge.PreviewAgentPackImport(store, pack.OutputDirectory);
        Assert.Equal(19, ChatBridge.ApplyAgentPack(store, resumed).AppliedCount);
    }

    private static void CheckPython(string directory, int exitCode, params string[] diagnostics)
    {
        string? executable = Environment.GetEnvironmentVariable("LOCARA_TEST_PYTHON");
        if (string.IsNullOrWhiteSpace(executable))
            return;

        using var process = Process.Start(new ProcessStartInfo(executable)
        {
            WorkingDirectory = directory,
            ArgumentList = { "-I", "validate.py" },
            RedirectStandardOutput = true,
            UseShellExecute = false
        });
        Assert.NotNull(process);
        string output = process.StandardOutput.ReadToEnd();
        Assert.True(process.WaitForExit(10_000));
        Assert.Equal(exitCode, process.ExitCode);
        foreach (string diagnostic in diagnostics)
            Assert.Contains(diagnostic, output);
    }
}
