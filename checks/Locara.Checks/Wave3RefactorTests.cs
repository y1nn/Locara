using System.Net.Http;
using System.Text.Json;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class Wave3RefactorTests
{
    private static byte[] MakeDeterministicBytes(int length, int seed)
    {
        var rng = new Random(seed);
        byte[] data = new byte[length];
        for (int i = 0; i < length; i++)
        {
            // Mix compressible runs and pseudo-random bytes to exercise LZ4 literals + matches.
            data[i] = (i & 63) < 24 ? (byte)((i >> 6) & 0xFF) : (byte)rng.Next(256);
        }
        return data;
    }

    [Fact]
    public void AiProviderAdapters_Resolve_CoversAllFiveProvidersAndRejectsUnknown()
    {
        var openai = AiProviderAdapters.Resolve("openai-compatible");
        Assert.Equal("openai-compatible", openai.Name);
        Assert.Null(openai.DefaultBaseUrl);
        Assert.True(openai.RequiresModel);
        Assert.True(openai.SupportsChatTeam);
        Assert.True(openai.SupportsModelListing);
        Assert.Equal("after_id", openai.ModelsQueryParameter);
        Assert.Equal("/chat/completions", openai.BuildRoute(new("openai-compatible", "gpt-4o", "")));

        var deepseek = AiProviderAdapters.Resolve("DeepSeek");
        Assert.Equal("deepseek", deepseek.Name);
        Assert.Equal("https://api.deepseek.com/v1", deepseek.DefaultBaseUrl);
        Assert.True(deepseek.RequiresModel);
        Assert.True(deepseek.SupportsChatTeam);
        Assert.True(deepseek.SupportsModelListing);
        Assert.Equal("/chat/completions", deepseek.BuildRoute(new("deepseek", "deepseek-chat", "")));

        var gemini = AiProviderAdapters.Resolve("GEMINI");
        Assert.Equal("gemini", gemini.Name);
        Assert.Equal("https://generativelanguage.googleapis.com/v1beta", gemini.DefaultBaseUrl);
        Assert.True(gemini.RequiresModel);
        Assert.True(gemini.SupportsChatTeam);
        Assert.True(gemini.SupportsModelListing);
        Assert.Equal("pageToken", gemini.ModelsQueryParameter);
        Assert.Equal(
            "/models/gemini-2.5%2Fpro:generateContent",
            gemini.BuildRoute(new("gemini", "gemini-2.5/pro", "")));

        var anthropic = AiProviderAdapters.Resolve("anthropic");
        Assert.Equal("anthropic", anthropic.Name);
        Assert.Equal("https://api.anthropic.com/v1", anthropic.DefaultBaseUrl);
        Assert.True(anthropic.RequiresModel);
        Assert.True(anthropic.SupportsChatTeam);
        Assert.True(anthropic.SupportsModelListing);
        Assert.Equal("after_id", anthropic.ModelsQueryParameter);
        Assert.Equal("/messages", anthropic.BuildRoute(new("anthropic", "claude-sonnet-4", "")));

        var azure = AiProviderAdapters.Resolve("azure");
        Assert.Equal("azure", azure.Name);
        Assert.Equal("https://api.cognitive.microsofttranslator.com", azure.DefaultBaseUrl);
        Assert.False(azure.RequiresModel);
        Assert.False(azure.SupportsChatTeam);
        Assert.False(azure.SupportsModelListing);
        Assert.Equal("/translate?api-version=3.0&to=ar", azure.BuildRoute(new("azure", "", "")));

        Assert.Throws<ArgumentException>(() => AiProviderAdapters.Resolve("unsupported-provider"));
    }

    [Fact]
    public void AiProviderAdapters_Authenticate_SetsExpectedHeadersPerProvider()
    {
        using (var req = new HttpRequestMessage(HttpMethod.Post, "https://example.invalid/v1/chat/completions"))
        {
            AiProviderAdapters.Resolve("openai-compatible")
                .Authenticate(req, new("openai-compatible", "m", "fixture-bearer-01", "https://example.invalid/v1"));
            Assert.Equal("Bearer", req.Headers.Authorization?.Scheme);
            Assert.Equal("fixture-bearer-01", req.Headers.Authorization?.Parameter);
        }

        using (var req = new HttpRequestMessage(HttpMethod.Post, "https://example.invalid/v1/chat/completions"))
        {
            AiProviderAdapters.Resolve("deepseek").Authenticate(req, new("deepseek", "m", ""));
            Assert.Null(req.Headers.Authorization);
        }

        using (var req = new HttpRequestMessage(HttpMethod.Post, "https://generativelanguage.googleapis.com/v1beta/models/m:generateContent"))
        {
            AiProviderAdapters.Resolve("gemini").Authenticate(req, new("gemini", "m", "fixture-gem-01"));
            Assert.Equal("fixture-gem-01", Assert.Single(req.Headers.GetValues("x-goog-api-key")));
        }

        using (var reqWithKey = new HttpRequestMessage(HttpMethod.Post, "https://api.anthropic.com/v1/messages"))
        using (var reqKeyless = new HttpRequestMessage(HttpMethod.Post, "https://api.anthropic.com/v1/messages"))
        {
            var anthropic = AiProviderAdapters.Resolve("anthropic");
            anthropic.Authenticate(reqWithKey, new("anthropic", "m", "fixture-anth-01"));
            anthropic.Authenticate(reqKeyless, new("anthropic", "m", ""));
            Assert.Equal("2023-06-01", Assert.Single(reqWithKey.Headers.GetValues("anthropic-version")));
            Assert.Equal("fixture-anth-01", Assert.Single(reqWithKey.Headers.GetValues("x-api-key")));
            Assert.Equal("2023-06-01", Assert.Single(reqKeyless.Headers.GetValues("anthropic-version")));
            Assert.False(reqKeyless.Headers.Contains("x-api-key"));
        }

        using (var reqWithRegion = new HttpRequestMessage(HttpMethod.Post, "https://api.cognitive.microsofttranslator.com/translate"))
        using (var reqNoRegion = new HttpRequestMessage(HttpMethod.Post, "https://api.cognitive.microsofttranslator.com/translate"))
        {
            var azure = AiProviderAdapters.Resolve("azure");
            azure.Authenticate(reqWithRegion, new("azure", "", "fixture-az-01", Region: "westeurope"));
            azure.Authenticate(reqNoRegion, new("azure", "", "", Region: "   "));
            Assert.Equal("fixture-az-01", Assert.Single(reqWithRegion.Headers.GetValues("Ocp-Apim-Subscription-Key")));
            Assert.Equal("westeurope", Assert.Single(reqWithRegion.Headers.GetValues("Ocp-Apim-Subscription-Region")));
            Assert.False(reqNoRegion.Headers.Contains("Ocp-Apim-Subscription-Key"));
            Assert.False(reqNoRegion.Headers.Contains("Ocp-Apim-Subscription-Region"));
        }
    }

    [Fact]
    public void AiProviderAdapters_BuildBodies_MatchProviderWireContracts()
    {
        var turns = new[] { new ChatTurn("user", "prev user"), new ChatTurn("assistant", "prev bot") };

        // OpenAI-compatible: response_format controlled by JsonMode
        var openai = AiProviderAdapters.Resolve("openai-compatible");
        var oaNoJson = JsonSerializer.SerializeToElement(
            openai.BuildTranslateBody(new("openai-compatible", "model-a", "", JsonMode: false), "prompt", ["hi"], 0.25));
        Assert.Equal("model-a", oaNoJson.GetProperty("model").GetString());
        Assert.Equal(0.25, oaNoJson.GetProperty("temperature").GetDouble(), 4);
        Assert.False(oaNoJson.TryGetProperty("response_format", out _));

        var oaJson = JsonSerializer.SerializeToElement(
            openai.BuildChatBody(new("openai-compatible", "model-a", "", JsonMode: true), "sys", turns, "payload", null));
        Assert.Equal("json_object", oaJson.GetProperty("response_format").GetProperty("type").GetString());
        Assert.False(oaJson.TryGetProperty("temperature", out _));
        Assert.Equal(4, oaJson.GetProperty("messages").GetArrayLength());
        Assert.Equal("system", oaJson.GetProperty("messages")[0].GetProperty("role").GetString());
        Assert.Equal("payload", oaJson.GetProperty("messages")[3].GetProperty("content").GetString());

        // DeepSeek: always emits response_format json_object even when JsonMode is false
        var deepseek = AiProviderAdapters.Resolve("deepseek");
        var dsBody = JsonSerializer.SerializeToElement(
            deepseek.BuildTranslateBody(new("deepseek", "deepseek-chat", "", JsonMode: false), "prompt", ["hi"], null));
        Assert.Equal("json_object", dsBody.GetProperty("response_format").GetProperty("type").GetString());

        // Gemini: maps assistant -> model, uses systemInstruction and responseMimeType
        var gemini = AiProviderAdapters.Resolve("gemini");
        var gemTranslate = JsonSerializer.SerializeToElement(
            gemini.BuildTranslateBody(new("gemini", "gemini-2.5-flash", ""), "prompt", ["hi"], null));
        Assert.Equal("application/json", gemTranslate.GetProperty("generationConfig").GetProperty("responseMimeType").GetString());
        Assert.Equal("prompt", gemTranslate.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString());

        var gemChat = JsonSerializer.SerializeToElement(
            gemini.BuildChatBody(new("gemini", "gemini-2.5-flash", ""), "sys prompt", turns, "batch data", 0.3));
        Assert.Equal("sys prompt", gemChat.GetProperty("systemInstruction").GetProperty("parts")[0].GetProperty("text").GetString());
        Assert.Equal("user", gemChat.GetProperty("contents")[0].GetProperty("role").GetString());
        Assert.Equal("model", gemChat.GetProperty("contents")[1].GetProperty("role").GetString());
        Assert.Equal("user", gemChat.GetProperty("contents")[2].GetProperty("role").GetString());
        Assert.Equal(0.3, gemChat.GetProperty("generationConfig").GetProperty("temperature").GetDouble(), 4);

        // Anthropic: ephemeral cache_control for non-empty system prompt, empty string when blank
        var anthropic = AiProviderAdapters.Resolve("anthropic");
        var anthTranslate = JsonSerializer.SerializeToElement(
            anthropic.BuildTranslateBody(new("anthropic", "claude-sonnet-4", ""), "prompt", ["hi"], null));
        Assert.Equal(8192, anthTranslate.GetProperty("max_tokens").GetInt32());

        var anthChatWithSys = JsonSerializer.SerializeToElement(
            anthropic.BuildChatBody(new("anthropic", "claude-sonnet-4", ""), "sys", turns, "batch", 0.1));
        Assert.Equal(JsonValueKind.Array, anthChatWithSys.GetProperty("system").ValueKind);
        Assert.Equal("ephemeral", anthChatWithSys.GetProperty("system")[0].GetProperty("cache_control").GetProperty("type").GetString());
        Assert.Equal(0.1, anthChatWithSys.GetProperty("temperature").GetDouble(), 4);

        var anthChatEmptySys = JsonSerializer.SerializeToElement(
            anthropic.BuildChatBody(new("anthropic", "claude-sonnet-4", ""), "", turns, "batch", null));
        Assert.Equal(JsonValueKind.String, anthChatEmptySys.GetProperty("system").ValueKind);
        Assert.Equal("", anthChatEmptySys.GetProperty("system").GetString());

        // Azure: [{"Text": ...}] array, chat unsupported
        var azure = AiProviderAdapters.Resolve("azure");
        var azBody = JsonSerializer.SerializeToElement(
            azure.BuildTranslateBody(new("azure", "", ""), "ignored", ["Hello", "World"], null));
        Assert.Equal(JsonValueKind.Array, azBody.ValueKind);
        Assert.Equal("Hello", azBody[0].GetProperty("Text").GetString());
        Assert.Equal("World", azBody[1].GetProperty("Text").GetString());
        Assert.Throws<NotSupportedException>(() => azure.BuildChatBody(new("azure", "", ""), "sys", turns, "data", null));
        Assert.Throws<NotSupportedException>(() => azure.ExtractText(JsonDocument.Parse("{}").RootElement));
    }

    [Fact]
    public void AiProviderAdapters_ExtractTextAndUsage_HandleProviderSpecificShapes()
    {
        // OpenAI / DeepSeek
        var openai = AiProviderAdapters.Resolve("openai-compatible");
        using (var doc = JsonDocument.Parse("""
            {
              "choices": [{"message": {"content": "{\"0\":\"مرحباً\"}"}, "finish_reason": "stop"}],
              "usage": {
                "prompt_tokens": 120,
                "completion_tokens": 45,
                "total_tokens": 180,
                "prompt_tokens_details": {"cached_tokens": 40},
                "completion_tokens_details": {"reasoning_tokens": 15}
              }
            }
            """))
        {
            Assert.Equal("{\"0\":\"مرحباً\"}", openai.ExtractText(doc.RootElement));
            var usage = openai.ExtractUsage(doc.RootElement);
            Assert.Equal(120, usage.InputTokens);
            Assert.Equal(45, usage.OutputTokens);
            Assert.Equal(180, usage.TotalTokens);
            Assert.Equal(40, usage.CachedInputTokens);
            Assert.Equal(15, usage.ReasoningTokens);
        }

        var deepseek = AiProviderAdapters.Resolve("deepseek");
        using (var doc = JsonDocument.Parse("""
            {
              "usage": {
                "prompt_tokens": 200,
                "completion_tokens": 50,
                "prompt_cache_hit_tokens": 150
              }
            }
            """))
        {
            var usage = deepseek.ExtractUsage(doc.RootElement);
            Assert.Equal(200, usage.InputTokens);
            Assert.Equal(50, usage.OutputTokens);
            Assert.Equal(250, usage.TotalTokens);
            Assert.Equal(150, usage.CachedInputTokens);
        }

        using (var refusal = JsonDocument.Parse("""{"choices": [{"message": {"refusal": "nope"}}]}"""))
            Assert.Throws<InvalidDataException>(() => openai.ExtractText(refusal.RootElement));

        using (var emptyLength = JsonDocument.Parse("""{"choices": [{"message": {"content": ""}, "finish_reason": "length"}]}"""))
        {
            var ex = Assert.Throws<InvalidDataException>(() => openai.ExtractText(emptyLength.RootElement));
            Assert.Contains("length", ex.Message, StringComparison.Ordinal);
        }

        // Gemini: skip thought parts when answer parts exist, fallback otherwise, detect blockReason
        var gemini = AiProviderAdapters.Resolve("gemini");
        using (var doc = JsonDocument.Parse("""
            {
              "candidates": [{
                "finishReason": "STOP",
                "content": {
                  "parts": [
                    {"text": "internal thought", "thought": true},
                    {"text": "{\"0\":\"سلام\"}"}
                  ]
                }
              }],
              "usageMetadata": {
                "promptTokenCount": 100,
                "candidatesTokenCount": 25,
                "totalTokenCount": 160,
                "cachedContentTokenCount": 30,
                "thoughtsTokenCount": 35
              }
            }
            """))
        {
            Assert.Equal("{\"0\":\"سلام\"}", gemini.ExtractText(doc.RootElement));
            var usage = gemini.ExtractUsage(doc.RootElement);
            Assert.Equal(100, usage.InputTokens);
            Assert.Equal(25, usage.OutputTokens);
            Assert.Equal(160, usage.TotalTokens);
            Assert.Equal(30, usage.CachedInputTokens);
            Assert.Equal(35, usage.ReasoningTokens);
        }

        using (var onlyThought = JsonDocument.Parse("""
            {"candidates": [{"content": {"parts": [{"text": "fallback-text", "thought": true}]}}]}
            """))
            Assert.Equal("fallback-text", gemini.ExtractText(onlyThought.RootElement));

        using (var blocked = JsonDocument.Parse("""{"promptFeedback": {"blockReason": "SAFETY"}}"""))
        {
            var ex = Assert.Throws<InvalidDataException>(() => gemini.ExtractText(blocked.RootElement));
            Assert.Contains("SAFETY", ex.Message, StringComparison.Ordinal);
        }

        // Anthropic: concatenate text blocks only, sum uncached + cache_creation + cache_read
        var anthropic = AiProviderAdapters.Resolve("anthropic");
        using (var doc = JsonDocument.Parse("""
            {
              "content": [
                {"type": "thinking", "thinking": "hidden"},
                {"type": "text", "text": "{\"0\":"},
                {"type": "text", "text": "\"نعم\"}"}
              ],
              "usage": {
                "input_tokens": 50,
                "cache_creation_input_tokens": 20,
                "cache_read_input_tokens": 80,
                "output_tokens": 10
              }
            }
            """))
        {
            Assert.Equal("{\"0\":\"نعم\"}", anthropic.ExtractText(doc.RootElement));
            var usage = anthropic.ExtractUsage(doc.RootElement);
            Assert.Equal(150, usage.InputTokens);
            Assert.Equal(10, usage.OutputTokens);
            Assert.Equal(160, usage.TotalTokens);
            Assert.Equal(80, usage.CachedInputTokens);
        }

        using (var stopped = JsonDocument.Parse("""{"content": [], "stop_reason": "max_tokens"}"""))
        {
            var ex = Assert.Throws<InvalidDataException>(() => anthropic.ExtractText(stopped.RootElement));
            Assert.Contains("max_tokens", ex.Message, StringComparison.Ordinal);
        }

        // Azure batch parsing
        var units = new[] { new Unit { Id = "u1" }, new Unit { Id = "u2" } };
        using (var azOk = JsonDocument.Parse("""[{"translations":[{"text":"أول"}]},{"translations":[{"text":"ثان"}]}]"""))
        {
            var parsed = AiProviderAdapters.ParseAzureBatchTranslations(azOk.RootElement, units);
            Assert.Equal("أول", parsed["u1"]);
            Assert.Equal("ثان", parsed["u2"]);
        }
        using (var azMismatch = JsonDocument.Parse("""[{"translations":[{"text":"واحد"}]}]"""))
            Assert.Throws<InvalidDataException>(() => AiProviderAdapters.ParseAzureBatchTranslations(azMismatch.RootElement, units));
        using (var azMalformed = JsonDocument.Parse("""[{"translations":[]},{"translations":[{"text":"x"}]}]"""))
            Assert.Throws<InvalidDataException>(() => AiProviderAdapters.ParseAzureBatchTranslations(azMalformed.RootElement, units));
    }

    [Fact]
    public void AiProviderAdapters_ParseModelsPage_ParsesPaginationAndFilters()
    {
        var gemini = AiProviderAdapters.Resolve("gemini");
        var gemModels = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var doc = JsonDocument.Parse("""
            {
              "models": [
                {"name": "models/gemini-2.5-flash", "supportedGenerationMethods": ["generateContent"]},
                {"name": "models/embedding-001", "supportedGenerationMethods": ["embedContent"]}
              ],
              "nextPageToken": "page-2"
            }
            """))
        {
            Assert.Equal("page-2", gemini.ParseModelsPage(doc.RootElement, gemModels));
            Assert.Equal(["gemini-2.5-flash"], gemModels.ToArray());
        }

        var anthropic = AiProviderAdapters.Resolve("anthropic");
        var anthModels = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var doc = JsonDocument.Parse("""
            {"data": [{"id": "claude-sonnet-4"}], "has_more": true, "last_id": "claude-sonnet-4"}
            """))
        {
            Assert.Equal("claude-sonnet-4", anthropic.ParseModelsPage(doc.RootElement, anthModels));
            Assert.Equal(["claude-sonnet-4"], anthModels.ToArray());
        }

        using (var badPage = JsonDocument.Parse("""{"data": [{"id": "claude-sonnet-4"}], "has_more": true}"""))
            Assert.Throws<InvalidDataException>(() => anthropic.ParseModelsPage(badPage.RootElement, anthModels));

        var openai = AiProviderAdapters.Resolve("openai-compatible");
        var oaModels = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var doc = JsonDocument.Parse("""
            {"data": [{"id": "gpt-4o"}, {"id": "bad\nmodel"}, {"id": ""}]}
            """))
        {
            Assert.Null(openai.ParseModelsPage(doc.RootElement, oaModels));
            Assert.Equal(["gpt-4o"], oaModels.ToArray());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnityFsCodec_BundleAndStream_RoundTripAndPreserve128KiBInteriorInvariant(bool blocksInfoAtEnd)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "locara-wave3-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            byte[] node1Original = MakeDeterministicBytes(180 * 1024 + 19, seed: 101);
            byte[] node2Original = MakeDeterministicBytes(160 * 1024 + 7, seed: 202);
            byte[] dataHash = Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();
            uint flags = (uint)(UnityFsBundle.CompressionLz4 | 0x40 | (blocksInfoAtEnd ? 0x80 : 0));

            var initialBundle = new UnityFsBundle
            {
                Version = 7,
                UnityVersion = "5.x.x",
                UnityRevision = "2022.3.10f1",
                Flags = flags,
                DataHash = dataHash
            };
            byte[] rawBundle = initialBundle.Write(
            [
                new UnityFsNode("CAB-alpha", 4u, node1Original),
                new UnityFsNode("CAB-alpha.resS", 0u, node2Original)
            ], out uint writtenCrc);

            string bundlePath = Path.Combine(tempDir, "bundle.unity3d");
            File.WriteAllBytes(bundlePath, rawBundle);

            // Cross-read with UnityFsBundle and UnityFsStream
            var parsed = UnityFsBundle.Read(rawBundle);
            Assert.Equal(writtenCrc, parsed.UncompressedStreamCrc32);
            Assert.Equal(2, parsed.Nodes.Count);
            Assert.Equal(node1Original, parsed.Nodes[0].Bytes);
            Assert.Equal(node2Original, parsed.Nodes[1].Bytes);

            Assert.Equal(["CAB-alpha"], UnityFsStream.ListSerializedNodeNames(bundlePath));
            Assert.Equal(node1Original, UnityFsStream.TryReadNode(bundlePath, "CAB-alpha"));
            Assert.Equal(node2Original, UnityFsStream.TryReadNode(bundlePath, "CAB-alpha.resS"));

            // Patch node 1 to a LARGER non-128KiB-aligned payload
            byte[] node1Larger = MakeDeterministicBytes(210 * 1024 + 37, seed: 303);
            string patchedLargerPath = Path.Combine(tempDir, "bundle-larger.unity3d");
            UnityFsStream.PatchNode(bundlePath, patchedLargerPath, "CAB-alpha", node1Larger, CancellationToken.None);

            var readLarger = UnityFsBundle.Read(File.ReadAllBytes(patchedLargerPath));
            Assert.Equal(node1Larger, readLarger.Nodes[0].Bytes);
            Assert.Equal(node2Original, readLarger.Nodes[1].Bytes);

            using (var fs = File.OpenRead(patchedLargerPath))
            {
                var header = UnityFsFormat.TryReadHeader(fs);
                Assert.NotNull(header);
                Assert.Equal(blocksInfoAtEnd, header.BlocksInfoAtEnd);
                Assert.True(header.Blocks.Count >= 3);
                for (int i = 0; i < header.Blocks.Count - 1; i++)
                    Assert.Equal(UnityFsFormat.ChunkSize, header.Blocks[i].Uncompressed);
            }

            // Patch node 1 to a SMALLER non-128KiB-aligned payload
            byte[] node1Smaller = MakeDeterministicBytes(95 * 1024 + 13, seed: 404);
            string patchedSmallerPath = Path.Combine(tempDir, "bundle-smaller.unity3d");
            UnityFsStream.PatchNode(bundlePath, patchedSmallerPath, "CAB-alpha", node1Smaller, CancellationToken.None);

            var readSmaller = UnityFsBundle.Read(File.ReadAllBytes(patchedSmallerPath));
            Assert.Equal(node1Smaller, readSmaller.Nodes[0].Bytes);
            Assert.Equal(node2Original, readSmaller.Nodes[1].Bytes);

            using (var fs = File.OpenRead(patchedSmallerPath))
            {
                var header = UnityFsFormat.TryReadHeader(fs);
                Assert.NotNull(header);
                Assert.True(header.Blocks.Count >= 2);
                for (int i = 0; i < header.Blocks.Count - 1; i++)
                    Assert.Equal(UnityFsFormat.ChunkSize, header.Blocks[i].Uncompressed);
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void UnityFsCodec_LowLevelPrimitives_Lz4Crc32AndErrors()
    {
        Assert.Equal(0xCBF43926u, UnityCrc32.Compute("123456789"u8));

        Assert.Empty(Lz4Block.Decompress([], 0));
        byte[] sample = MakeDeterministicBytes(64 * 1024 + 5, seed: 505);
        byte[] compressed = Lz4Block.Compress(sample);
        Assert.Equal(sample, Lz4Block.Decompress(compressed, sample.Length));

        Assert.Throws<NotSupportedException>(() =>
            UnityFsFormat.DecompressChunk(new byte[8], 16, UnityFsFormat.CompressionLzma));
        Assert.Throws<InvalidDataException>(() =>
            UnityFsFormat.DecompressChunk(new byte[4], 8, UnityFsFormat.CompressionNone));
    }
}
