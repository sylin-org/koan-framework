using Koan.AI.Connector.Gemini.Tests.Support;
using Koan.AI.Connectors.Testing;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Sources;

namespace Koan.AI.Connector.Gemini.Tests.Specs;

/// <summary>
/// Activation through a real <c>AddKoan()</c> host: zero network at startup, inactive without a key, active from the
/// configured key or either environment variable, and the endpoint descriptor <c>GET /ai/sources</c> and the runtime
/// facts project.
/// </summary>
public sealed class GeminiActivationSpec
{
    private const string GeminiSource = "gemini";

    [Fact]
    public async Task Without_any_key_the_cloud_source_is_inactive_and_its_descriptor_says_how_to_enable_it()
    {
        var ct = TestContext.Current.CancellationToken;
        using var env = new EnvironmentVariableScope((GeminiWire.GeminiKeyVariable, null), (GeminiWire.GoogleKeyVariable, null));
        await using var server = await AiWireServer.Start(ct);
        // Not pinned by the switchboard: an unkeyed source that nothing names stays unused.
        var settings = GeminiWire.HostSettings(server, apiKey: null);
        settings.Remove("Koan:Providers:Ai");
        await using var host = await AiWireHost.Start(settings, ct);

        host.Get<IAiSourceRegistry>().TryGetSource(GeminiSource, out _).Should().BeFalse();
        var descriptor = host.Get<IAiEndpointCatalog>().Get(GeminiSource);
        descriptor.Should().NotBeNull();
        descriptor!.State.Should().Be(AiEndpointState.Unauthenticated);
        descriptor.Transport.Should().Be("cloud");
        descriptor.SetupHint.Should().Contain("Koan:Ai:Gemini:ApiKey")
            .And.Contain(GeminiWire.GeminiKeyVariable)
            .And.Contain(GeminiWire.GoogleKeyVariable);
        server.Exchanges.Should().BeEmpty("activation makes no network call");
    }

    [Fact]
    public async Task A_configured_key_publishes_the_gemini_source_and_a_functional_descriptor_without_network()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        await using var host = await AiWireHost.Start(GeminiWire.HostSettings(server), ct);

        var source = host.Get<IAiSourceRegistry>().GetSource(GeminiSource);
        source.Should().NotBeNull();
        source!.Provider.Should().Be(GeminiSource);
        source.Priority.Should().Be(50);
        source.Members.Should().ContainSingle().Which.ConnectionString.TrimEnd('/').Should().Be(server.BaseUrl);
        source.Capabilities.Should().ContainKey("Chat").WhoseValue.Model.Should().Be(GeminiWire.ChatModel);
        source.Capabilities.Should().ContainKey("Embedding").WhoseValue.Dimensions.Should().Be(3072);
        source.Capabilities.Keys.Should().Contain([AiCapability.Tools, AiCapability.Streaming, AiCapability.JsonSchema]);

        var descriptor = host.Get<IAiEndpointCatalog>().Get(GeminiSource);
        descriptor.Should().NotBeNull();
        descriptor!.State.Should().Be(AiEndpointState.Functional);
        descriptor.ProviderFamily.Should().Be(GeminiSource);
        descriptor.BaselinePriority.Should().Be(50);
        descriptor.Capabilities.Should().Contain([AiCapability.Chat, AiCapability.Embed, AiCapability.Tools, AiCapability.Streaming]);
        GeminiWire.Posts(server).Should().BeEmpty("activation sends no model request; it reads the model listing once");
    }

    [Theory]
    [InlineData(GeminiWire.GeminiKeyVariable, GeminiWire.GoogleKeyVariable)]
    [InlineData(GeminiWire.GoogleKeyVariable, GeminiWire.GeminiKeyVariable)]
    public async Task An_environment_key_activates_the_source_and_is_the_value_sent_on_the_wire(string setVariable, string clearedVariable)
    {
        var ct = TestContext.Current.CancellationToken;
        var envKey = "gemini-env-test-not-a-real-key-" + setVariable.Length;
        using var env = new EnvironmentVariableScope((setVariable, envKey), (clearedVariable, null));
        await using var server = await AiWireServer.Start(ct);
        server.Enqueue("POST", GeminiWire.GenerateContentPath, AiWireResponse.Json(GeminiWire.TextResponse("env key ok", 1, 2)));
        await using var host = await AiWireHost.Start(GeminiWire.HostSettings(server, apiKey: null), ct);
        using var scope = host.Enter();

        host.Get<IAiEndpointCatalog>().Get(GeminiSource)!.State.Should().Be(AiEndpointState.Functional);
        var text = await Ai.Chat("hello", ct);

        text.Should().Be("env key ok");
        GeminiWire.Posts(server).Should().ContainSingle().Which.Header(GeminiWire.ApiKeyHeader).Should().Be(envKey);
    }
}
