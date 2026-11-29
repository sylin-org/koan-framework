using Koan.AI.Connector.OpenAI.Options;
using Koan.AI.Connector.OpenAI.Tests.Support;
using Koan.AI.Connectors.Testing;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;
using Koan.AI.Contracts.Routing;
using Koan.AI.Contracts.Sources;
using Koan.AI.Resilience;
using Microsoft.Extensions.Logging.Abstractions;

namespace Koan.AI.Connector.OpenAI.Tests;

/// <summary>
/// Provider <c>glm</c> through a real <c>AddKoan()</c> host configured purely by settings and environment: activation
/// from each key source, the published source and descriptor (what <c>GET /ai/sources</c> and the startup facts
/// project), source-targeted routing beside <c>openai</c>, and the dialect differences that are GLM's alone.
/// </summary>
public sealed class GlmProviderActivationSpec : IAsyncLifetime
{
    private const string GlmFakeKey = "0123456789abcdef0123456789abcdef.notArealGlmSecret";
    private const string EnvFakeKey = "fedcba9876543210fedcba9876543210.notArealEnvSecret";
    private const string OpenAiFakeKey = "sk-test-not-a-real-key-0123456789";

    private EnvironmentScope? _environment;
    private AiWireServer _glm = null!;
    private AiWireServer _openai = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _environment = EnvironmentScope.WithoutProviderKeys();
        _glm = await AiWireServer.Start(Ct);
        _openai = await AiWireServer.Start(Ct);
    }

    public async ValueTask DisposeAsync()
    {
        await _glm.DisposeAsync();
        await _openai.DisposeAsync();
        _environment?.Dispose();
    }

    [Fact]
    public async Task Glm_is_inactive_without_a_key_and_publishes_an_Unavailable_descriptor_with_the_setup_hint()
    {
        await using var host = await AiWireHost.Start(new Dictionary<string, string?>
        {
            ["Koan:Ai:Glm:BaseUrl"] = GlmBase,
            ["Koan:Ai:OpenAI:Transport"] = "cloud"
        }, Ct);

        host.Get<IAiSourceRegistry>().TryGetSource("glm", out _).Should().BeFalse();
        var descriptor = host.Get<IAiEndpointCatalog>().Get("glm");
        descriptor.Should().NotBeNull();
        descriptor!.State.Should().Be(AiEndpointState.Unavailable);
        descriptor.SetupHint.Should().Contain("Koan:Ai:Glm:ApiKey").And.Contain("GLM_API_KEY").And.Contain("ZHIPU_API_KEY");
        _glm.Exchanges.Should().BeEmpty("activation makes no network call");
    }

    [Fact]
    public async Task Glm_activates_from_Koan_Ai_Glm_ApiKey_with_a_source_and_descriptor_carrying_only_documented_capabilities()
    {
        await using var host = await AiWireHost.Start(GlmSettings(withKey: true), Ct);

        var source = host.Get<IAiSourceRegistry>().GetSource("glm");
        source.Should().NotBeNull();
        source!.Provider.Should().Be("glm");
        source.Priority.Should().Be(49);
        source.Members.Should().ContainSingle().Which.ConnectionString.Should().Be(GlmBase);
        source.Capabilities.Keys.Should().BeEquivalentTo(new[]
        {
            AiCapability.Chat, AiCapability.Vision, AiCapability.Streaming, AiCapability.Tools, AiCapability.JsonMode, "Embedding"
        });
        source.Capabilities[AiCapability.Chat].Model.Should().Be("glm-5.1");
        source.Capabilities[AiCapability.Vision].Model.Should().Be("glm-5.3-flash");
        source.Capabilities["Embedding"].Model.Should().Be("embedding-3");
        source.Capabilities["Embedding"].Dimensions.Should().Be(2048);

        var descriptor = host.Get<IAiEndpointCatalog>().Get("glm");
        descriptor.Should().NotBeNull();
        descriptor!.State.Should().Be(AiEndpointState.Functional);
        descriptor.Transport.Should().Be("cloud");
        descriptor.ProviderFamily.Should().Be("glm");
        descriptor.BaselinePriority.Should().Be(49);
        descriptor.Detail.Should().Contain(GlmBase);
        descriptor.Capabilities.Should().Contain(new[]
        {
            AiCapability.Chat, AiCapability.Streaming, AiCapability.Tools, AiCapability.JsonMode, AiCapability.Vision, AiCapability.Embed
        });
        descriptor.Capabilities.Should().NotContain(new[]
        {
            AiCapability.JsonSchema, AiCapability.Imagine, AiCapability.Speak, AiCapability.ModelList, AiCapability.PdfIn
        });
        descriptor.Detail.Should().NotContain(GlmFakeKey);

        host.Get<IAiAdapterRegistry>().Get("glm").Should().NotBeNull();
        _glm.Exchanges.Should().BeEmpty("activation makes no network call");
    }

    [Theory]
    [InlineData("GLM_API_KEY")]
    [InlineData("ZHIPU_API_KEY")]
    public async Task Glm_activates_from_an_environment_key_and_sends_it_as_the_bearer_token(string variable)
    {
        using var key = EnvironmentScope.Set([(variable, EnvFakeKey)]);
        _glm.Enqueue("POST", GlmChatPath, AiWireResponse.Json(ChatCompletionsWire.Completion("glm-5.1", "env key works", 3, 2)));
        await using var host = await AiWireHost.Start(GlmSettings(withKey: false), Ct);
        using var ambient = host.Enter();

        host.Get<IAiSourceRegistry>().TryGetSource("glm", out _).Should().BeTrue();
        var text = await Ai.Chat("ping", new ChatOptions { Source = "glm" }, Ct);

        text.Should().Be("env key works");
        _glm.Exchanges.Where(static e => e.Method == "POST").Should().ContainSingle()
            .Which.Header("Authorization").Should().Be($"Bearer {EnvFakeKey}");
    }

    [Fact]
    public async Task Source_targeted_routing_reaches_only_the_glm_server_while_openai_is_also_configured()
    {
        _glm.Enqueue("POST", GlmChatPath, AiWireResponse.Json(ChatCompletionsWire.Completion("glm-5.1", "from glm", 3, 2)));
        _openai.Enqueue("POST", "/v1/chat/completions", AiWireResponse.Json(ChatCompletionsWire.Completion("gpt-4.1-mini", "from openai", 3, 2)));
        await using var host = await AiWireHost.Start(BothProviders(), Ct);
        using var ambient = host.Enter();

        var targeted = await Ai.ChatResult("who are you?", new ChatOptions { Source = "glm" }, Ct);

        targeted.Text.Should().Be("from glm");
        targeted.AdapterId.Should().Be("glm");
        _glm.Exchanges.Where(static e => e.Method == "POST").Should().ContainSingle().Which.Path.Should().Be(GlmChatPath);
        _openai.Exchanges.Where(static e => e.Method == "POST").Should().BeEmpty();

        // Without a source hint the higher-priority openai source (52 > 49) serves the request.
        var untargeted = await Ai.ChatResult("and you?", Ct);
        untargeted.AdapterId.Should().Be("openai");
        _openai.Exchanges.Where(static e => e.Method == "POST").Should().ContainSingle().Which.Path.Should().Be("/v1/chat/completions");
        _glm.Exchanges.Where(static e => e.Method == "POST").Should().ContainSingle();
    }

    [Fact]
    public async Task Koan_Providers_Ai_glm_pins_untargeted_requests_to_glm()
    {
        _glm.Enqueue("POST", GlmChatPath, AiWireResponse.Json(ChatCompletionsWire.Completion("glm-5.1", "pinned glm", 3, 2)));
        var settings = BothProviders();
        settings["Koan:Providers:Ai"] = "glm";
        await using var host = await AiWireHost.Start(settings, Ct);
        using var ambient = host.Enter();

        var result = await Ai.ChatResult("hello", Ct);

        result.Text.Should().Be("pinned glm");
        result.AdapterId.Should().Be("glm");
        _openai.Exchanges.Where(static e => e.Method == "POST").Should().BeEmpty();
    }

    [Fact]
    public async Task International_endpoint_advertises_no_embeddings_and_Embed_fails_correctively_without_a_request()
    {
        await using var host = await AiWireHost.Start(new Dictionary<string, string?>
        {
            ["Koan:Ai:Glm:ApiKey"] = GlmFakeKey,
            ["Koan:Ai:Glm:BaseUrl"] = "https://api.z.ai/api/paas/v4",
            ["Koan:Ai:OpenAI:Transport"] = "cloud"
        }, Ct);

        var source = host.Get<IAiSourceRegistry>().GetSource("glm");
        source.Should().NotBeNull();
        source!.Capabilities.Keys.Should().NotContain("Embedding");
        var descriptor = host.Get<IAiEndpointCatalog>().Get("glm");
        descriptor!.Capabilities.Should().NotContain(AiCapability.Embed);
        descriptor.Detail.Should().Contain("/embeddings");

        var adapter = (IEmbedAdapter)host.Get<IAiAdapterRegistry>().Get("glm")!;
        var act = () => adapter.Embed(new AiEmbeddingsRequest { Input = ["x"] }, Ct);
        (await act.Should().ThrowAsync<NotSupportedException>()).Which.Message
            .Should().Contain("https://open.bigmodel.cn/api/paas/v4").And.NotContain(GlmFakeKey);
    }

    [Fact]
    public async Task Image_request_naming_only_the_text_default_is_sent_with_the_vision_model()
    {
        _glm.Enqueue("POST", GlmChatPath, AiWireResponse.Json(ChatCompletionsWire.Completion("glm-5.3-flash", "a red pixel", 20, 3)));
        var options = new GlmOptions { ApiKey = GlmFakeKey, BaseUrl = GlmBase };
        using var adapter = new GlmAdapter(
            AiHttpClientFactory.Create(new AiRetryOptions(), new RecordingTimeProvider(), TimeSpan.FromSeconds(30), new Uri(GlmBase)),
            NullLogger<GlmAdapter>.Instance,
            options);

        var response = await adapter.Chat(new AiChatRequest
        {
            Model = "glm-5.1",
            Messages =
            [
                new AiMessage("user", "What is in the image?")
                {
                    Parts =
                    [
                        new AiMessagePart { Type = "text", Text = "What is in the image?" },
                        new AiMessagePart { Type = "image", Data = new byte[] { 0x89, 0x50, 0x4E, 0x47 }, MimeType = "image/png" }
                    ]
                }
            ]
        }, Ct);

        response.Text.Should().Be("a red pixel");
        var json = _glm.Exchanges.Should().ContainSingle().Which.RequireJson();
        json.GetProperty("model").GetString().Should().Be("glm-5.3-flash");
        var parts = json.GetProperty("messages")[0].GetProperty("content").EnumerateArray().ToArray();
        parts.Select(static p => p.GetProperty("type").GetString()).Should().Equal("text", "image_url");
        parts[1].GetProperty("image_url").GetProperty("url").GetString().Should().StartWith("data:image/png;base64,");
    }

    [Fact]
    public async Task ListModels_reports_configured_models_without_a_network_call()
    {
        var options = new GlmOptions { ApiKey = GlmFakeKey, BaseUrl = GlmBase };
        using var adapter = new GlmAdapter(
            AiHttpClientFactory.Create(new AiRetryOptions(), new RecordingTimeProvider(), TimeSpan.FromSeconds(30), new Uri(GlmBase)),
            NullLogger<GlmAdapter>.Instance,
            options);

        var models = await adapter.ListModels(Ct);

        models.Select(static m => m.Name).Should().Equal("glm-5.1", "glm-5.3-flash", "embedding-3");
        models.Should().OnlyContain(static m => m.AdapterId == "glm");
        _glm.Exchanges.Should().BeEmpty("GLM documents no model-listing route");
    }

    [Fact]
    public async Task Image_request_naming_an_explicit_non_default_model_is_sent_with_that_model()
    {
        _glm.Enqueue("POST", GlmChatPath, AiWireResponse.Json(ChatCompletionsWire.Completion("glm-4.6v", "a red pixel", 20, 3)));
        var options = new GlmOptions { ApiKey = GlmFakeKey, BaseUrl = GlmBase };
        using var adapter = new GlmAdapter(
            AiHttpClientFactory.Create(new AiRetryOptions(), new RecordingTimeProvider(), TimeSpan.FromSeconds(30), new Uri(GlmBase)),
            NullLogger<GlmAdapter>.Instance,
            options);

        await adapter.Chat(new AiChatRequest
        {
            Model = "glm-4.6v",
            Messages =
            [
                new AiMessage("user", "What is in the image?")
                {
                    Parts =
                    [
                        new AiMessagePart { Type = "text", Text = "What is in the image?" },
                        new AiMessagePart { Type = "image", Data = new byte[] { 0x89, 0x50, 0x4E, 0x47 }, MimeType = "image/png" }
                    ]
                }
            ]
        }, Ct);

        var json = _glm.Exchanges.Should().ContainSingle().Which.RequireJson();
        json.GetProperty("model").GetString().Should().Be("glm-4.6v", "only the text default is swapped for the vision model");
    }

    [Fact]
    public async Task Inspection_makes_no_call_and_says_the_models_were_not_network_verified()
    {
        var options = new GlmOptions { ApiKey = GlmFakeKey, BaseUrl = GlmBase };
        using var adapter = new GlmAdapter(
            AiHttpClientFactory.Create(new AiRetryOptions(), new RecordingTimeProvider(), TimeSpan.FromSeconds(30), new Uri(GlmBase)),
            NullLogger<GlmAdapter>.Instance,
            options);

        var inspection = await adapter.InspectAsync(new AiSourceCandidate { Provider = "glm", Endpoint = GlmBase }, Ct);

        inspection.Provider.Should().Be("glm");
        inspection.Available.Should().BeTrue("the health monitor reads Available as probe success");
        inspection.ModelsAvailable.Should().BeFalse("no model catalog was inspected");
        inspection.Models.Should().Equal("glm-5.1", "glm-5.3-flash", "embedding-3");
        inspection.Detail.Should().Contain("network-verified").And.NotContain(GlmFakeKey);
        _glm.Exchanges.Should().BeEmpty("GLM documents no probe route");
    }

    private string GlmBase => _glm.BaseUrl + GlmWireProfile.VersionSegment;

    private static string GlmChatPath => GlmWireProfile.VersionSegment + "/chat/completions";

    private Dictionary<string, string?> GlmSettings(bool withKey)
    {
        var settings = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Koan:Ai:Glm:BaseUrl"] = GlmBase,
            ["Koan:Ai:OpenAI:Transport"] = "cloud"
        };

        if (withKey)
        {
            settings["Koan:Ai:Glm:ApiKey"] = GlmFakeKey;
        }

        return settings;
    }

    private Dictionary<string, string?> BothProviders()
    {
        var settings = GlmSettings(withKey: true);
        settings["Koan:Ai:OpenAI:ApiKey"] = OpenAiFakeKey;
        settings["Koan:Ai:OpenAI:BaseUrl"] = _openai.BaseUrl;
        return settings;
    }
}
