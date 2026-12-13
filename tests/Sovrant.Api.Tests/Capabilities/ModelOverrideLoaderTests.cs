using Xunit;
using Microsoft.Extensions.Logging.Abstractions;
using Sovrant.Api.Capabilities;

namespace Sovrant.Api.Tests.Capabilities;

/// <summary>Tests for <see cref="ModelOverrideLoader"/>.</summary>
[Collection(Sovrant.Api.Tests.ProcessEnvironmentCollection.Name)]
public sealed class ModelOverrideLoaderTests
{
    private readonly ModelCapabilityRegistry _registry = new(NullLogger<ModelCapabilityRegistry>.Instance);

    // Fixed clock so the suite never depends on today's date vs. the bundled `expires` values.
    private static readonly FakeClock s_clock = new(new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero));

    private sealed class FakeClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private ModelOverrideLoader NewLoader(TimeProvider? clock = null) =>
        new(_registry, NullLogger<ModelOverrideLoader>.Instance, clock ?? s_clock);

    [Fact]
    public void LoadAll_ExpiredBundledOverrides_AreSkipped()
    {
        // Far-future clock: every bundled entry with an `expires` date is past it.
        var loader = NewLoader(new FakeClock(new DateTimeOffset(2100, 1, 1, 0, 0, 0, TimeSpan.Zero)));

        loader.LoadAll();

        var caps = _registry.GetCapabilities("gemma4:12b");
        Assert.NotEqual(CapabilitySource.Bundled, caps.Source);
        Assert.NotEqual("gemma-4", caps.Family);
    }

    [Fact]
    public void LoadAll_RegistersBundledOverrides()
    {
        var loader = NewLoader();

        loader.LoadAll();

        // The bundled model-overrides.json keeps the Ollama gemma4:* glob. (The OpenRouter google/gemma-4-* one was
        // retired once OpenRouter advertised tool support, and Ollama tags no longer alias to OpenRouter ids.)
        var caps = _registry.GetCapabilities("gemma4:27b");
        Assert.Equal(CapabilitySource.Bundled, caps.Source);
        Assert.True(caps.NativeTools);
        Assert.True(caps.ThinkingMode);
        Assert.True(caps.OllamaTemplateWorkaround);
        Assert.Equal("gemma-4", caps.Family);
        Assert.Equal(262144, caps.MaxContext);
    }

    [Fact]
    public void LoadAll_RegistersAliases()
    {
        var loader = NewLoader();

        loader.LoadAll();

        Assert.Equal("google/gemma-4-26b", _registry.Normalize("gemma-4-26b-a4b-it"));
        // Ollama tags are not aliased to OpenRouter ids: they keep the Ollama template workaround.
        Assert.Equal("gemma4:27b", _registry.Normalize("gemma4:27b"));
    }

    [Fact]
    public void LoadAll_OllamaGlob_SetsWorkaround()
    {
        var loader = NewLoader();

        loader.LoadAll();

        // gemma4:* should have ollama_template_workaround = true
        var caps = _registry.GetCapabilities("gemma4:12b");
        Assert.True(caps.OllamaTemplateWorkaround);
        Assert.Equal(CapabilitySource.Bundled, caps.Source);
    }

    [Theory]
    [InlineData("gpt-4o-mini", "gpt-4o")]
    [InlineData("gpt-4o-2024-08-06", "gpt-4o")]
    [InlineData("gpt-4-turbo-preview", "gpt-4")]
    [InlineData("gpt-4.1", "gpt-4.1")]
    [InlineData("o1-preview", "o1")]
    [InlineData("o3-mini", "o3")]
    [InlineData("o4-mini", "o4")]
    [InlineData("claude-3-5-sonnet-20241022", "claude-3.5")]
    [InlineData("claude-3-7-sonnet-latest", "claude-3.7")]
    [InlineData("claude-sonnet-4-5", "claude-4")]
    [InlineData("claude-opus-4-7", "claude-4")]
    [InlineData("claude-haiku-4-5-20251001", "claude-4")]
    [InlineData("gemini-1.5-pro", "gemini-1.5")]
    [InlineData("gemini-2.0-flash", "gemini-2")]
    [InlineData("openai/gpt-4o-mini:online", null)]
    public void LoadAll_NativeWebSearchSupportedModels_FlagSet(string modelId, string? expectedFamily)
    {
        var loader = NewLoader();

        loader.LoadAll();

        var caps = _registry.GetCapabilities(modelId);
        Assert.True(caps.SupportsNativeWebSearch, $"Expected {modelId} to support native web search");
        Assert.Equal(CapabilitySource.Bundled, caps.Source);
        if (expectedFamily is not null)
            Assert.Equal(expectedFamily, caps.Family);
    }

    [Fact]
    public void LoadAll_UnsupportedModel_NativeWebSearchFalse()
    {
        var loader = NewLoader();

        loader.LoadAll();

        // Llama models have no native web search wiring
        var caps = _registry.GetCapabilities("meta-llama/llama-3-70b-instruct");
        Assert.False(caps.SupportsNativeWebSearch);
    }

    [Fact]
    public void LoadAll_EnvironmentVariableNativeWebSearch_OverridesDefault()
    {
        var envKey = "SOVRANT_MODEL_CAPABILITIES";
        var original = Environment.GetEnvironmentVariable(envKey);
        try
        {
            Environment.SetEnvironmentVariable(envKey, "custom-model:supports_native_web_search=true");

            var loader = NewLoader();
            loader.LoadAll();

            var caps = _registry.GetCapabilities("custom-model");
            Assert.True(caps.SupportsNativeWebSearch);
            Assert.Equal(CapabilitySource.User, caps.Source);
        }
        finally
        {
            Environment.SetEnvironmentVariable(envKey, original);
        }
    }

    [Fact]
    public void LoadAll_EnvironmentVariable_OverridesBundled()
    {
        // Set env var before loading
        var envKey = "SOVRANT_MODEL_CAPABILITIES";
        var original = Environment.GetEnvironmentVariable(envKey);
        try
        {
            Environment.SetEnvironmentVariable(envKey, "google/gemma-4-27b:native_tools=false");

            var loader = NewLoader();
            loader.LoadAll();

            var caps = _registry.GetCapabilities("google/gemma-4-27b");
            // Env override (User source) should override the bundled glob
            Assert.False(caps.NativeTools);
            Assert.Equal(CapabilitySource.User, caps.Source);
        }
        finally
        {
            Environment.SetEnvironmentVariable(envKey, original);
        }
    }
}
