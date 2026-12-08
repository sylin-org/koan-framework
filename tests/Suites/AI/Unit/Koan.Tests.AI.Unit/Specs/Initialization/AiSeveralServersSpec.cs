using System.Net;
using System.Net.Sockets;
using Koan.AI;
using Koan.AI.Catalog;
using Koan.AI.Connectors.Testing;
using Koan.AI.Contracts.Models;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.AI.Unit.Specs.Initialization;

/// <summary>
/// A source with several servers (AI7b-b2): Ollama lists them in <c>Koan:Ai:Ollama:Endpoints</c>, each is a route
/// child of the source's node, the source serves while any child serves, and a call takes the first serving child in
/// declared order. One endpoint is the node itself, with no children; <c>auto</c> in a list is Misconfigured.
/// </summary>
[Trait("Category", "Unit")]
public sealed class AiSeveralServersSpec
{
    private const string Model = "llama3.2";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_call_fails_over_to_the_second_server_when_the_first_is_down_and_the_source_serves_degraded()
    {
        var down = UnusedLoopback();
        await using var up = await Ollama("from the second server");
        await using var host = await Start(down, up.BaseUrl);

        var node = await Settled(host);

        (await Ai.Chat("hello", Ct)).Should().Be("from the second server");
        up.Exchanges.Should().Contain(exchange => exchange.Path == "/api/chat");
        node.Status.State.Should().Be(NodeState.Degraded, "the source serves while any server does");
        node.Status.Reason.Should().Be(AdapterReason.Unreachable, "the source names the dead server, not its catalog");
        node.Status.Message.Should().StartWith("One of its targets cannot serve; ")
            .And.Contain(node.RouteChild(down).Id);
        node.RouteChild(down).Status.State.Should().Be(NodeState.Unavailable);
        node.RouteChild(down).Status.Reason.Should().Be(AdapterReason.Unreachable);
        node.RouteChild(up.BaseUrl).Status.Serves.Should().BeTrue();
        Ai.Sources.All().Single(source => source.Id == "ollama").Routes.Select(each => (each.Route, each.Status!.Serves))
            .Should().Equal([(down, false), (up.BaseUrl, true)],
                "the snapshot lists the routes in order, each with its child's state");
    }

    [Fact]
    public async Task With_both_servers_up_a_call_goes_to_the_first()
    {
        await using var first = await Ollama("from the first server");
        await using var second = await Ollama("from the second server");
        await using var host = await Start(first.BaseUrl, second.BaseUrl);

        var node = await Settled(host);

        (await Ai.Chat("hello", Ct)).Should().Be("from the first server");
        node.Status.State.Should().Be(NodeState.Ready);
        second.Exchanges.Should().NotContain(exchange => exchange.Path == "/api/chat");
    }

    [Fact]
    public async Task With_no_server_serving_a_call_fails_with_the_first_servers_reason_and_no_server_sees_it()
    {
        await using var first = await Ollama("from the first server", listing: false);
        await using var second = await Ollama("from the second server", listing: false);
        await using var host = await Start(first.BaseUrl, second.BaseUrl);

        var node = await Settled(host);

        node.Status.Serves.Should().BeFalse();
        node.Status.Correction.Should().Contain(first.BaseUrl).And.NotContain(second.BaseUrl,
            "the source takes the first server's reason");
        var chat = () => Ai.Chat("hello", Ct);
        await chat.Should().ThrowAsync<Exception>();
        first.Exchanges.Concat(second.Exchanges).Should().NotContain(exchange => exchange.Path == "/api/chat",
            "the call goes through the node, which refuses before the adapter");
    }

    [Fact]
    public async Task One_endpoint_is_the_node_itself_with_no_route_children()
    {
        await using var only = await Ollama("from the only server");
        await using var host = await Start(only.BaseUrl);

        var node = await Settled(host);

        node.Declaration.Route.Should().Be(only.BaseUrl);
        node.Declaration.Routes.Should().BeEmpty();
        AiSourceSlot.Of(node)!.Serving().Should().BeSameAs(node);
        node.Status.State.Should().Be(NodeState.Ready);
        (await Ai.Chat("hello", Ct)).Should().Be("from the only server");
    }

    [Fact]
    public async Task Auto_in_a_list_is_misconfigured_and_the_host_starts()
    {
        await using var host = await Start("auto", "http://ollama.example:11434");

        var node = await Settled(host);

        node.Status.State.Should().Be(NodeState.Unavailable);
        node.Status.Reason.Should().Be(AdapterReason.Misconfigured);
        node.Status.Message.Should().Contain("Koan:Ai:Ollama:Endpoints").And.Contain("auto");
        node.Status.Correction.Should().Contain("Name every server in Koan:Ai:Ollama:Endpoints");
    }

    // The source's node once it has run: a node that cannot serve keeps its verdict.
    private static async Task<AdapterNode> Settled(KoanTestHost host)
    {
        var node = AiSourceSlot.Of(host.GetRequiredService<AdapterGraph>(), "ollama")!.Node;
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

    // An Ollama server on a loopback port: its model listing names the default model (or, without a listing, fails as
    // a server that cannot serve), and a generate answers.
    private static async Task<AiWireServer> Ollama(string answer, bool listing = true)
    {
        var server = await AiWireServer.Start(Ct);
        server.Handle(static exchange => exchange.Path == "/api/tags",
            _ => listing
                ? AiWireResponse.Json($$"""{"models":[{"name":"{{Model}}","model":"{{Model}}"}]}""")
                : AiWireResponse.Status(503));
        server.Handle(static exchange => exchange.Path == "/api/chat",
            _ => AiWireResponse.Json($$"""{"model":"{{Model}}","message":{"role":"assistant","content":"{{answer}}"},"done":true,"done_reason":"stop"}"""));
        return server;
    }

    // A loopback address nothing listens on: the port the OS handed out, released again.
    private static string UnusedLoopback()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return $"http://127.0.0.1:{port}";
    }

    private static Task<KoanTestHost> Start(params string[] endpoints)
        => KoanTestHost.Start(
            _ => { },
            host =>
            {
                // The vendor CLIs this project references must not be found, whatever this machine has installed.
                foreach (var key in new[] { "Koan:Ai:AnthropicCli:Executable", "Koan:Ai:OpenAiCli:Executable", "Koan:Ai:GeminiCli:Executable", "Koan:Ai:Agy:Executable" })
                    host.WithSetting(key, "koan-spec-missing-cli");
                host.WithSetting("Koan:Ai:AutoDiscoveryEnabled", "false");
                host.WithSetting("Koan:Providers:Ai.Chat", "ollama");
                host.WithSetting("Koan:Ai:Ollama:DefaultModel", Model);
                for (var i = 0; i < endpoints.Length; i++) host.WithSetting($"Koan:Ai:Ollama:Endpoints:{i}", endpoints[i]);
            },
            ct: Ct);
}
