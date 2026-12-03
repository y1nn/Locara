using System.Text.Json;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class ProviderCachingAndUsageTests
{
    private const string AnthropicReply = """
        {
          "content":[{"type":"text","text":"{}"}],
          "usage":{"input_tokens":90,"cache_creation_input_tokens":40,"cache_read_input_tokens":60,"output_tokens":30}
        }
        """;
    private const string GeminiReply = """{"candidates":[{"content":{"parts":[{"text":"{}"}]}}]}""";
    private const string ChatReply = """{"choices":[{"message":{"content":"{}"}}]}""";

    [Theory]
    [InlineData(null, 0.2)]
    [InlineData(0.1, 0.1)]
    public async Task AnthropicChatCachesSystemInstructionsAndAccountsForCacheTokens(
        double? customTemperature, double expectedTemperature)
    {
        const string instructions = "Translate game dialogue.";
        var (response, body) = await TestHelpers.CallLoopback(200, AnthropicReply, url =>
        {
            var provider = new ApiProvider(new("anthropic", "claude-sonnet-4-6", "k", url));
            return customTemperature is { } temp
                ? provider.RequestChatWithUsage(instructions, null, "{}", default, temp)
                : provider.RequestChatWithUsage(instructions, null, "{}", default);
        });

        using var request = JsonDocument.Parse(body);
        var system = Assert.Single(request.RootElement.GetProperty("system").EnumerateArray());
        Assert.Equal("text", system.GetProperty("type").GetString());
        Assert.Equal(instructions, system.GetProperty("text").GetString());
        Assert.Equal("ephemeral", system.GetProperty("cache_control").GetProperty("type").GetString());
        Assert.Equal(expectedTemperature, request.RootElement.GetProperty("temperature").GetDouble());
        Assert.Equal(new TokenUsage(190, 30, 220, 60, 0), response.Tokens);
    }

    [Fact]
    public async Task StructuredRequestsForwardTemperatureIncludingNull()
    {
        var (withUsage, withoutTemperatureBody) = await TestHelpers.CallLoopback(200, AnthropicReply, url =>
            new ApiProvider(new("anthropic", "claude-sonnet-4-6", "k", url))
                .RequestStructuredWithUsage("", "{}", default, temperature: null));
        using var withoutTemperature = JsonDocument.Parse(withoutTemperatureBody);
        Assert.Equal("", withoutTemperature.RootElement.GetProperty("system").GetString());
        Assert.False(withoutTemperature.RootElement.TryGetProperty("temperature", out _));
        Assert.Equal("{}", withUsage.Content);

        var (content, withTemperatureBody) = await TestHelpers.CallLoopback(200, ChatReply, url =>
            new ApiProvider(new("openai-compatible", "gpt-4o", "k", url, JsonMode: true))
                .RequestStructured("Translate.", "{}", default, temperature: 0));
        using var withTemperature = JsonDocument.Parse(withTemperatureBody);
        Assert.Equal(0d, withTemperature.RootElement.GetProperty("temperature").GetDouble());
        Assert.Equal("json_object", withTemperature.RootElement.GetProperty("response_format").GetProperty("type").GetString());
        Assert.Equal("{}", content);
    }

    [Theory]
    [InlineData("openai-compatible", " O1-mini ", false)]
    [InlineData("openai-compatible", "o3-mini", false)]
    [InlineData("openai-compatible", "o4-mini", false)]
    [InlineData("openai-compatible", "gpt-5", false)]
    [InlineData("openai-compatible", "gpt-6.2-sol", false)]
    [InlineData("deepseek", "deepseek-reasoner", false)]
    [InlineData("openai-compatible", "deepseek-r1", false)]
    [InlineData("openai-compatible", "qwq-32b", false)]
    [InlineData("openai-compatible", "gpt-4o", true)]
    [InlineData("deepseek", "deepseek-chat", true)]
    [InlineData("gemini", "gemini-2.5-pro", true)]
    [InlineData("anthropic", "claude-sonnet-4-6", true)]
    public async Task ChatPayloadIncludesTemperatureForSupportedModels(string provider, string model, bool supported)
    {
        Assert.Equal(supported, ApiProvider.SupportsCustomTemperature(provider, model));
        string reply = provider switch
        {
            "gemini" => GeminiReply,
            "anthropic" => AnthropicReply,
            _ => ChatReply
        };
        var (_, body) = await TestHelpers.CallLoopback(200, reply, url =>
            new ApiProvider(new(provider, model, "k", url))
                .RequestChatWithUsage("Translate.", null, "{}", default, temperature: 0.1));

        using var request = JsonDocument.Parse(body);
        var temperatureContainer = request.RootElement;
        if (provider == "gemini")
        {
            Assert.False(temperatureContainer.TryGetProperty("temperature", out _));
            temperatureContainer = temperatureContainer.GetProperty("generationConfig");
            Assert.Equal("application/json", temperatureContainer.GetProperty("responseMimeType").GetString());
        }
        Assert.Equal(supported, temperatureContainer.TryGetProperty("temperature", out var temperature));
        if (supported) Assert.Equal(0.1, temperature.GetDouble());
    }

    [Fact]
    public void EmptyModelSupportsCustomTemperature() =>
        Assert.True(ApiProvider.SupportsCustomTemperature("openai-compatible", "  "));

    [Theory]
    [InlineData(155, 155)]
    [InlineData(0, 150)]
    public void GeminiUsageTracksCachedContentAndThoughts(int reportedTotal, int expectedTotal)
    {
        var response = JsonSerializer.SerializeToElement(new
        {
            usageMetadata = new
            {
                promptTokenCount = 100, candidatesTokenCount = 30, totalTokenCount = reportedTotal,
                cachedContentTokenCount = 40, thoughtsTokenCount = 20
            }
        });
        var provider = new ApiProvider(new("gemini", "gemini-2.5-pro", "k"));

        Assert.Equal(new TokenUsage(100, 30, expectedTotal, 40, 20), provider.ExtractUsage(response));
    }

    [Theory]
    [InlineData(145, 145)]
    [InlineData(0, 130)]
    public void OpenAiUsageTracksCachedPromptAndReasoningWithinCompletion(int reportedTotal, int expectedTotal)
    {
        var response = JsonSerializer.SerializeToElement(new
        {
            usage = new
            {
                prompt_tokens = 100, completion_tokens = 30, total_tokens = reportedTotal,
                prompt_tokens_details = new { cached_tokens = 40 },
                completion_tokens_details = new { reasoning_tokens = 20 }
            }
        });
        var provider = new ApiProvider(new("openai-compatible", "o3-mini", "k", "http://127.0.0.1/v1"));

        Assert.Equal(new TokenUsage(100, 30, expectedTotal, 40, 20), provider.ExtractUsage(response));
    }

    [Theory]
    [InlineData("null", 52)]
    [InlineData("{}", 52)]
    [InlineData("{\"cached_tokens\":0}", 0)]
    public void DeepSeekUsageFallsBackToCacheHitsWhenCachedTokenDetailsAreMissing(string promptDetails, int expectedCached)
    {
        using var response = JsonDocument.Parse($$"""
            {
              "usage":{
                "prompt_tokens":75,"completion_tokens":25,"total_tokens":100,"prompt_cache_hit_tokens":52,
                "prompt_tokens_details":{{promptDetails}}
              }
            }
            """);
        var provider = new ApiProvider(new("deepseek", "deepseek-chat", "k"));

        Assert.Equal(new TokenUsage(75, 25, 100, expectedCached, 0), provider.ExtractUsage(response.RootElement));
    }

    [Fact]
    public void TokenUsageAddsAllCountersAndAcceptsLegacyValues()
    {
        Assert.Equal(new TokenUsage(110, 50, 165, 50, 18),
            new TokenUsage(70, 30, 100, 35, 10) + new TokenUsage(40, 20, 65, 15, 8));

        var legacy = JsonSerializer.Deserialize<TokenUsage>("""{"InputTokens":90,"OutputTokens":30,"TotalTokens":120}""");
        Assert.Equal(new TokenUsage(90, 30, 120), legacy);
        var (input, output, total) = legacy!;
        Assert.Equal((90L, 30L, 120L), (input, output, total));

        // ExtraThinkingTokens separates Gemini external thoughts from OpenAI/DeepSeek completion-inclusive reasoning_tokens
        Assert.Equal(20L, new TokenUsage(100, 30, 150, 0, 20).ExtraThinkingTokens);
        Assert.Equal(0L, new TokenUsage(100, 30, 130, 0, 20).ExtraThinkingTokens);
    }

    [Theory]
    [InlineData("openai/o3-mini", false)]
    [InlineData("openai/gpt-5", false)]
    [InlineData("openai/gpt-4o", true)]
    public async Task TranslateRespectsSupportsCustomTemperatureIncludingPrefixedRouterSlugs(string model, bool expectTemp)
    {
        Assert.Equal(expectTemp, ApiProvider.SupportsCustomTemperature("openai-compatible", model));
        var unit = new Unit { Id = "1", Source = "Save", Context = "" };
        var (translations, body) = await TestHelpers.CallLoopback(200, """{"choices":[{"message":{"content":"{\"1\":\"حفظ\"}"}}]}""", url =>
            new ApiProvider(new("openai-compatible", model, "k", url))
                .Translate([unit], new Dictionary<string, string>(), default));

        Assert.Equal("حفظ", translations["1"]);
        using var request = JsonDocument.Parse(body);
        Assert.Equal(expectTemp, request.RootElement.TryGetProperty("temperature", out _));
    }
}
