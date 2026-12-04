using Koan.AI.Connector.OpenAI.Options;
using Koan.AI.Resilience;
using Koan.Core.Nodes;
using Koan.Testing.Integration;

namespace Koan.AI.Connector.OpenAI.Tests;

/// <summary>
/// The AI family's conformance class on the layer's OpenAI wire, through provider <c>openai</c>: the adapter is pointed
/// at a loopback port by its configured base URL and given its key, and it inherits core's specs and the family's
/// capability specs.
/// </summary>
public sealed class OpenAiConformance : OpenAiWireConformance
{
    [Theory]
    [InlineData(" text-embedding-3-small ", 1536)]
    [InlineData("TEXT-EMBEDDING-3-LARGE", 3072)]
    [InlineData("custom-embedding", null)]
    public void The_source_advertises_the_documented_width_of_its_default_embedding_model(string model, int? width)
    {
        using var graph = new AdapterGraph(TimeProvider.System);
        var options = new OpenAiOptions { EmbeddingModel = model };
        var adapter = new OpenAiAdapter(options, new AiRetryOptions(), graph);

        adapter.Ai.DefaultLimits.Dimension.Should().Be(width);
    }

    /// <inheritdoc />
    protected override string Section => "Koan:Ai:OpenAI";

    /// <inheritdoc />
    protected override string Provider => "openai";

    /// <inheritdoc />
    protected override IReadOnlyList<string> CredentialEnvironment => ["OPENAI_API_KEY"];

    /// <inheritdoc />
    protected override void Configure(KoanIntegrationHost.Builder host, int port, string credential)
        => host.WithSetting($"{Section}:BaseUrl", $"http://127.0.0.1:{port}")
            .WithSetting($"{Section}:ApiKey", credential)
            .WithSetting("Koan:Providers:Ai", Provider)
            // The machine's real codex CLI must not join the topology.
            .WithSetting("Koan:Ai:OpenAiCli:Executable", "koan-conformance-no-such-codex");
}
