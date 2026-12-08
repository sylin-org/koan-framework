using Koan.AI;
using Koan.AI.Catalog;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Routing;
using Koan.Core.Diagnostics;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.AI.Unit.Specs.Initialization;

/// <summary>
/// Nothing configured disappears silently (AI7b-b1): a leftover <c>Koan:Ai:Sources</c> entry is refused at compose,
/// and its correction names the adapter's own list setting. The host starts; the named source's node is Misconfigured
/// with the correction, an entry naming no known source is a rejected fact with the same correction, and the other
/// sources are unaffected.
/// </summary>
[Trait("Category", "Unit")]
public sealed class AiRefusedConfigurationSpec
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_leftover_named_source_for_a_known_provider_makes_that_node_misconfigured()
    {
        await using var host = await Start(
            ("Koan:Ai:Sources:enterprise:Provider", "ollama"),
            ("Koan:Ai:Sources:enterprise:ollama:Urls:0", "http://ollama-1.corp:11434"),
            ("Koan:Ai:Ollama:Endpoints:0", "http://ollama.example:11434"));

        var node = await Settled(host, "ollama");
        node.Status.State.Should().Be(NodeState.Unavailable);
        node.Status.Reason.Should().Be(AdapterReason.Misconfigured);
        node.Status.Message.Should().Contain("Koan:Ai:Sources:enterprise")
            .And.Contain("lists its servers in its adapter's own route setting");
        node.Status.Correction.Should().Contain("List Ollama AI Provider's servers in Koan:Ai:Ollama:Endpoints")
            .And.Contain("remove Koan:Ai:Sources:enterprise");

        (await Settled(host, "stub-cloud")).Status.Serves.Should().BeTrue("a refused source leaves the others alone");
        host.GetRequiredService<AiElection>().For(AiVerb.Chat).Source.Should().Be("stub-cloud");
    }

    [Theory]
    [InlineData("nope")]
    [InlineData(null)]
    public async Task A_leftover_named_source_for_no_known_provider_is_a_rejected_fact_with_the_correction(string? provider)
    {
        await using var host = await Start(
            ("Koan:Ai:Sources:vault:Provider", provider),
            ("Koan:Ai:Sources:vault:Priority", "55"));

        var fact = host.GetRequiredService<IKoanRuntimeFacts>().Current.Facts
            .Should().ContainSingle(each => each.Code == "ai.sources.refused").Subject;
        fact.State.Should().Be(KoanFactState.Rejected);
        fact.Subject.Should().Be("Koan:Ai:Sources:vault");
        fact.Summary.Should().Contain("Koan:Ai:Sources:vault").And.Contain("named AI sources are not read");
        fact.Correction.Should().Contain("Remove Koan:Ai:Sources:vault").And.Contain("the list Koan:Ai:Ollama:Endpoints");

        (await Settled(host, "stub-cloud")).Status.Serves.Should().BeTrue();
    }

    [Fact]
    public async Task Ollama_placed_twice_starts_the_host_with_its_node_misconfigured()
    {
        await using var host = await Start(
            ("ConnectionStrings:Ollama", "http://ollama-a.example:11434"),
            ("Koan:Ai:Ollama:Endpoints:0", "http://ollama-b.example:11434"));

        var node = await Settled(host, "ollama");
        node.Status.Reason.Should().Be(AdapterReason.Misconfigured);
        node.Status.Message.Should().Contain("Ollama placement is configured twice");
        node.Status.Correction.Should().Contain("ConnectionStrings:Ollama").And.Contain("Koan:Ai:Ollama:Endpoints");
    }

    // A node's status once it has run: a node that cannot serve keeps its verdict.
    private static async Task<AdapterNode> Settled(KoanTestHost host, string source)
    {
        var node = AiSourceSlot.Of(host.GetRequiredService<AdapterGraph>(), source)!.Node;
        try
        {
            await node.Ready(Ct);
        }
        catch (Exception) when (!Ct.IsCancellationRequested)
        {
            // The status says why.
        }

        return node;
    }

    private static Task<KoanTestHost> Start(params (string Key, string? Value)[] settings)
        => KoanTestHost.Start(
            services => services.AddAiProvider(_ => new StubCloud()),
            host =>
            {
                // The vendor CLIs this project references must not be found, whatever this machine has installed.
                foreach (var key in new[] { "Koan:Ai:AnthropicCli:Executable", "Koan:Ai:OpenAiCli:Executable", "Koan:Ai:GeminiCli:Executable", "Koan:Ai:Agy:Executable" })
                    host.WithSetting(key, "koan-spec-missing-cli");
                host.WithSetting("Koan:Ai:AutoDiscoveryEnabled", "false");
                foreach (var (key, value) in settings) host.WithSetting(key, value);
            },
            ct: Ct);

    private sealed class StubCloud : IChat
    {
        public string Id => "stub-cloud";
        public string Name => "Stub Cloud";
        public string Type => "stub";
        public AiProfile Ai { get; } = new() { Transport = AiTransport.Cloud, Priority = 100 };

        public Task<AiChatResponse> Chat(AiChatRequest request, CancellationToken ct = default)
            => throw new NotSupportedException();
    }
}
