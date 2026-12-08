using Koan.AI.Catalog;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.AI.Connector.OpenAI.Options;
using Koan.AI.Connector.OpenAI.Tests.Support;
using Koan.AI.Connectors.Testing;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;
using Koan.AI.Resilience;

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

    // An executable no machine has, so the Codex CLI source is not usable and only the Cloud sources answer.
    private const string NoCodexExecutable = "koan-test-no-such-codex";

    private EnvironmentScope? _environment;
    private AiWireServer _glm = null!;
    private AiWireServer _openai = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // T4: open the test's host flow in the constructor, so the host InitializeAsync builds joins it.
    private readonly IDisposable _hostFlow = Koan.Core.Hosting.App.AppHost.OpenFlow();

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
    public async Task Glm_is_inactive_without_a_key_and_publishes_an_Unauthenticated_descriptor_with_the_setup_hint()
    {
        await using var host = await AiWireHost.Start(new Dictionary<string, string?>
        {
            ["Koan:Ai:Glm:BaseUrl"] = GlmBase,
            ["Koan:Ai:OpenAiCli:Executable"] = NoCodexExecutable
        }, Ct);

        var descriptor = await host.Source("glm", Ct);
        descriptor.Status.State.Should().Be(NodeState.Inactive, "an unkeyed source nothing elects is not in use");
        descriptor.Status.Reason.Should().Be(AdapterReason.NotConfigured);
        descriptor.Status.Correction.Should().Contain("Koan:Ai:Glm:ApiKey").And.Contain("GLM_API_KEY").And.Contain("ZHIPU_API_KEY");
        _glm.Exchanges.Should().BeEmpty("activation makes no network call");
    }

    [Fact]
    public async Task Glm_activates_from_Koan_Ai_Glm_ApiKey_with_a_source_and_descriptor_carrying_only_documented_capabilities()
    {
        await using var host = await AiWireHost.Start(GlmSettings(withKey: true), Ct);

        var source = AiSourceSlot.Of(host.Get<AdapterGraph>(), "glm");
        source.Should().NotBeNull();
        source!.Provider.Id.Should().Be("glm");
        source.Profile.Priority.Should().Be(49);
        source.Node.Route.Should().Be(GlmBase, "the source node's route is the configured base URL");
        source.Profile.DefaultModels[AiVerb.Chat].Should().Be("glm-5.1");
        source.Profile.DefaultModels[AiVerb.Embed].Should().Be("embedding-3");
        source.Profile.DefaultLimits.Dimension.Should().Be(2048);

        var descriptor = await host.Source("glm", Ct);
        descriptor.Status.Serves.Should().BeTrue();
        descriptor.Transport.Should().Be("cloud");
        descriptor.ProviderFamily.Should().Be("glm");
        descriptor.BaselinePriority.Should().Be(49);
        descriptor.Capabilities.Should().Contain(new[]
        {
            AiCapability.Chat, AiCapability.Streaming, AiCapability.Tools, AiCapability.Vision, AiCapability.Embed, AiCapability.BatchEmbed
        });
        descriptor.Capabilities.Should().NotContain(new[]
        {
            AiCapability.JsonSchema, AiCapability.Imagine, AiCapability.Speak, AiCapability.ModelList, AiCapability.PdfIn
        });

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

        var node = host.Get<AdapterGraph>().Node(AiSourceSlot.NodeId("glm"));
        await node.Ready(Ct);
        node.Status.Serves.Should().BeTrue();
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
    public async Task International_endpoint_advertises_no_embeddings_and_its_adapter_does_not_embed()
    {
        await using var host = await AiWireHost.Start(new Dictionary<string, string?>
        {
            ["Koan:Ai:Glm:ApiKey"] = GlmFakeKey,
            ["Koan:Ai:Glm:BaseUrl"] = "https://api.z.ai/api/paas/v4",
            ["Koan:Ai:OpenAiCli:Executable"] = NoCodexExecutable
        }, Ct);

        var descriptor = await host.Source("glm", Ct);
        descriptor.Capabilities.Should().NotContain(AiCapability.Embed);

        AiSourceSlot.Of(host.Get<AdapterGraph>(), "glm")!.Provider.Should().NotBeAssignableTo<IEmbed>(
            "an endpoint without /embeddings is a GLM adapter without the embed verb, so election skips it");
    }

    [Fact]
    public async Task Image_request_naming_only_the_text_default_is_sent_with_the_vision_model()
    {
        _glm.Enqueue("POST", GlmChatPath, AiWireResponse.Json(ChatCompletionsWire.Completion("glm-5.3-flash", "a red pixel", 20, 3)));
        var options = new GlmOptions { ApiKey = GlmFakeKey, BaseUrl = GlmBase };
        using var node = await WireNode.Ready(graph => GlmAdapter.Create(options, new AiRetryOptions(), graph));
        var adapter = node.Adapter;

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
    public void The_adapter_is_no_catalog_and_no_native_schema_and_names_its_configured_defaults()
    {
        var options = new GlmOptions { ApiKey = GlmFakeKey, BaseUrl = GlmBase };
        using var graph = new AdapterGraph(TimeProvider.System);
        var adapter = GlmAdapter.Create(options, new AiRetryOptions(), graph);

        adapter.Should().NotBeAssignableTo<IAiModelCatalog>("GLM documents no model-listing route, so it claims no authority over its models");
        adapter.Should().NotBeAssignableTo<INativeSchema>("GLM documents json_object only, so a schema is instructed");
        adapter.Ai.DefaultModels.Should().BeEquivalentTo(new Dictionary<AiVerb, string>
        {
            [AiVerb.Chat] = "glm-5.1",
            [AiVerb.Embed] = "embedding-3"
        });
        _glm.Exchanges.Should().BeEmpty("the catalog is the configured defaults");
    }

    [Fact]
    public async Task Image_request_naming_an_explicit_non_default_model_is_sent_with_that_model()
    {
        _glm.Enqueue("POST", GlmChatPath, AiWireResponse.Json(ChatCompletionsWire.Completion("glm-4.6v", "a red pixel", 20, 3)));
        var options = new GlmOptions { ApiKey = GlmFakeKey, BaseUrl = GlmBase };
        using var node = await WireNode.Ready(graph => GlmAdapter.Create(options, new AiRetryOptions(), graph));
        var adapter = node.Adapter;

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
    public async Task The_catalog_makes_no_call_and_says_its_defaults_are_not_a_listing()
    {
        await using var host = await AiWireHost.Start(GlmSettings(withKey: true), Ct);

        var snapshot = await AiSourceSlot.Of(host.Get<AdapterGraph>(), "glm")!.Catalog.Read(Ct);

        snapshot.Authoritative.Should().BeFalse("GLM documents no model listing, so the catalog holds its declared defaults");
        snapshot.Models.Select(static model => model.Name).Should().Contain(["glm-5.1", "embedding-3"]);
        _glm.Exchanges.Should().BeEmpty("GLM documents no probe route");
    }

    private string GlmBase => _glm.BaseUrl + GlmWireProfile.VersionSegment;

    private static string GlmChatPath => GlmWireProfile.VersionSegment + "/chat/completions";

    private Dictionary<string, string?> GlmSettings(bool withKey)
    {
        var settings = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Koan:Ai:Glm:BaseUrl"] = GlmBase,
            ["Koan:Ai:OpenAiCli:Executable"] = NoCodexExecutable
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
