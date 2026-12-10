using Koan.AI;
using Koan.AI.Catalog;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;
using Koan.AI.Routing;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Core.Security;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.AI.Unit.Specs.Initialization;

/// <summary>
/// A source's truth is its node, and which source serves a verb is one record per verb: a call goes through the
/// source's node, so a node that cannot serve fails the call with its own reason before the adapter is reached; a
/// runtime selection changes only the record, never a node; a source whose node does not serve cannot be selected.
/// </summary>
public sealed class AiSourceRecordSpec
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_source_configured_for_chat_without_its_credential_fails_the_call_with_its_nodes_reason_and_never_reaches_the_adapter()
    {
        var keyless = new Counting("keyless", priority: 50, keyed: false);
        await using var host = await Start([keyless], settings: [("Koan:Providers:Ai.Chat", "keyless")]);

        var node = Node(host, "keyless");
        node.Required.Should().BeTrue("the configured source is elected for chat");

        var chat = () => Ai.Chat("hello", Ct);
        (await chat.Should().ThrowAsync<Exception>()).Which.Message.Should().Contain("No credential was found");
        node.Status.Serves.Should().BeFalse();
        node.Status.Reason.Should().Be(AdapterReason.NotConfigured);
        keyless.Calls.Should().Be(0, "the call goes through the node, which refuses before the adapter");
    }

    [Fact]
    public async Task A_source_the_environment_gate_refuses_fails_a_call_naming_it_with_the_gates_reason_and_never_reaches_the_adapter()
    {
        var gated = new GatedImagine();
        await using var host = await Start([gated], environment: "Production");

        var node = Node(host, "gated");
        var imagine = () => Ai.ImagineArtifact("a chalkboard poster", new ImagineOptions { Source = "gated" }, Ct);
        (await imagine.Should().ThrowAsync<Exception>()).Which.Message.Should().Contain("environment gate refused");
        node.Status.Serves.Should().BeFalse();
        node.Status.Reason.Should().Be(AdapterReason.Disabled);
        node.Status.Correction.Should().Be("Allow gated imagining here.");
        gated.Calls.Should().Be(0);
    }

    [Fact]
    public async Task Selecting_a_source_for_chat_changes_the_chat_record_and_where_chat_goes_and_reset_restores_it()
    {
        var a = new Counting("a", priority: 60);
        var b = new Counting("b", priority: 40);
        await using var host = await Start([a, b]);
        var election = host.GetRequiredService<AiElection>();
        election.For(AiVerb.Chat).Source.Should().Be("a");

        Ai.Sources.Select("b", "Chat");

        election.For(AiVerb.Chat).Should().Match<AiElected>(record => record.Source == "b" && record.Reason == "selected");
        (await Ai.Chat("hello", Ct)).Should().Be("b");
        b.Calls.Should().Be(1);
        a.Calls.Should().Be(0);

        Ai.Sources.Reset();

        election.For(AiVerb.Chat).Source.Should().Be("a");
        (await Ai.Chat("hello", Ct)).Should().Be("a");
        a.Calls.Should().Be(1);
    }

    [Fact]
    public async Task A_global_selection_replaces_every_verb_the_source_carries_and_no_other()
    {
        var a = new Counting("a", priority: 60);
        var b = new CountingEmbedder("b", priority: 40);
        var c = new ImagineEmbedder("c", priority: 70);
        await using var host = await Start([a, b, c]);
        var election = host.GetRequiredService<AiElection>();
        election.For(AiVerb.Chat).Source.Should().Be("a");
        election.For(AiVerb.Embed).Source.Should().Be("c");
        election.For(AiVerb.Imagine).Source.Should().Be("c");

        Ai.Sources.Select("b");

        election.For(AiVerb.Chat).Source.Should().Be("b");
        election.For(AiVerb.Embed).Source.Should().Be("b");
        election.For(AiVerb.Imagine).Should().Match<AiElected>(record => record.Source == "c" && record.Reason != "selected",
            "b does not imagine, so its selection leaves imagine's record alone");
        election.VerbsOf("b").Should().BeEquivalentTo([AiVerb.Chat, AiVerb.Embed]);
    }

    [Fact]
    public async Task A_runtime_selection_changes_the_record_and_no_node()
    {
        var a = new Counting("a", priority: 60);
        var b = new Counting("b", priority: 40);
        await using var host = await Start([a, b]);
        var nodeA = Node(host, "a");
        var nodeB = Node(host, "b");
        nodeA.Required.Should().BeTrue("compose elected a for chat");
        nodeB.Required.Should().BeFalse();
        nodeB.Status.Serves.Should().BeTrue("b is ready too");
        // The graph's own readiness also covers referenced connectors' nodes that settle in the background, so the
        // spec compares only the nodes it started and settled.
        var stateBefore = (nodeA.Status.State, nodeB.Status.State);

        Ai.Sources.Select("b", "Chat");

        (await Ai.Chat("hello", Ct)).Should().Be("b");
        nodeA.Required.Should().BeTrue("a node's Required is compose's, never changed at runtime");
        nodeB.Required.Should().BeFalse();
        (nodeA.Status.State, nodeB.Status.State).Should().Be(stateBefore);
    }

    [Fact]
    public async Task Selecting_a_source_whose_node_is_unavailable_throws_with_that_nodes_reason_and_leaves_the_record()
    {
        var a = new Counting("a", priority: 60);
        var keyless = new CountingEmbedder("keyless", priority: 40, keyed: false);
        await using var host = await Start([a, keyless], settings: [("Koan:Providers:Ai.Embed", "keyless")]);
        var election = host.GetRequiredService<AiElection>();
        var node = Node(host, "keyless");
        node.Status.State.Should().Be(NodeState.Unavailable, "an elected source whose credential is missing cannot serve");
        var before = election.For(AiVerb.Chat);

        var select = () => Ai.Sources.Select("keyless", "Chat");

        select.Should().Throw<InvalidOperationException>()
            .WithMessage("AI source 'keyless' is Unavailable (NotConfigured) and cannot be selected: No credential was found*Koan:Ai:keyless:ApiKey*");
        election.For(AiVerb.Chat).Should().Be(before);
        keyless.Calls.Should().Be(0);
    }

    private static AdapterNode Node(KoanTestHost host, string source)
        => AiSourceSlot.Of(host.GetRequiredService<AdapterGraph>(), source)!.Node;

    // A started host runs its nodes in the background; the specs read their sources settled.
    private static async Task<KoanTestHost> Start(
        IReadOnlyList<IAiProvider> adapters,
        (string Key, string Value)[]? settings = null,
        string? environment = null)
    {
        var host = await KoanTestHost.Start(
            services =>
            {
                // Each adapter is a provider instance of its own; AddAiProvider keys by type, and these share types.
                foreach (var adapter in adapters) services.AddSingleton(adapter);
            },
            builder =>
            {
                // The vendor CLIs this project references must not be found, whatever this machine has installed.
                foreach (var key in new[] { "Koan:Ai:AnthropicCli:Executable", "Koan:Ai:OpenAiCli:Executable", "Koan:Ai:GeminiCli:Executable", "Koan:Ai:Agy:Executable" })
                    builder.WithSetting(key, "koan-spec-missing-cli");
                foreach (var (key, value) in settings ?? []) builder.WithSetting(key, value);
                if (environment is not null) builder.WithEnvironment(environment);
            },
            ct: Ct);

        // Only the spec's own sources: a referenced connector's node may wait out its discovery timeout.
        var graph = host.GetRequiredService<AdapterGraph>();
        foreach (var slot in adapters.Select(adapter => AiSourceSlot.Of(graph, adapter.Id)).OfType<AiSourceSlot>())
        {
            try
            {
                await slot.Node.Ready(Ct);
            }
            catch (Exception) when (!Ct.IsCancellationRequested)
            {
                // A source that cannot serve keeps its node's status; specs read it.
            }
        }

        return host;
    }

    private static AdapterProfile Keyed(string id, bool keyed)
        => keyed ? new AdapterProfile() : new AdapterProfile { Credential = new CredentialResolver().FromOptions($"Koan:Ai:{id}:ApiKey", null) };

    private class Counting(string id, int priority, bool keyed = true) : IChat
    {
        public int Calls { get; protected set; }
        public string Id => id;
        public string Name => id;
        public string Type => "stub";
        public AiProfile Ai { get; } = new() { Transport = AiTransport.Local, Priority = priority, Node = Keyed(id, keyed) };

        public Task<AiChatResponse> Chat(AiChatRequest request, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(new AiChatResponse { Text = id, Finish = AiFinishReason.Stop, AdapterId = id });
        }
    }

    private class CountingEmbedder(string id, int priority, bool keyed = true) : Counting(id, priority, keyed), IEmbed
    {
        public Task<AiEmbeddingsResponse> Embed(AiEmbeddingsRequest request, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(new AiEmbeddingsResponse { Vectors = [[1f]], Dimension = 1 });
        }
    }

    private sealed class ImagineEmbedder(string id, int priority) : IEmbed, IImagine
    {
        public string Id => id;
        public string Name => id;
        public string Type => "stub";
        public AiProfile Ai { get; } = new() { Transport = AiTransport.Local, Priority = priority };

        public Task<AiEmbeddingsResponse> Embed(AiEmbeddingsRequest request, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<ImagineResponse> Imagine(ImagineRequest request, CancellationToken ct = default)
            => throw new NotSupportedException();
    }

    private sealed class GatedImagine : IImagine
    {
        public int Calls { get; private set; }
        public string Id => "gated";
        public string Name => "Gated";
        public string Type => "stub";
        public AiProfile Ai { get; } = new()
        {
            Transport = AiTransport.Local,
            Gate = new KoanMagic("Gated imagining", "It runs an unaudited model.", "Allow gated imagining here.")
        };

        public Task<ImagineResponse> Imagine(ImagineRequest request, CancellationToken ct = default)
        {
            Calls++;
            throw new NotSupportedException();
        }
    }
}
