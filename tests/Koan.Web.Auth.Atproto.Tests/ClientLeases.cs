using System.Net;
using Koan.Web.Auth.Connector.Atproto.Protocol;
using Xunit;

namespace Koan.Web.Auth.Atproto.Tests;

/// <summary>
/// The signed-in clients a process keeps are bounded (core's <c>BoundedMemo</c>, rented per operation): past capacity
/// the one used least recently is evicted and disposed, and a failed send forgets its client, disposed once the send
/// returns it.
/// </summary>
public sealed class ClientLeases
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_process_holds_no_more_signed_in_clients_than_its_capacity()
    {
        await using var world = await SessionWorld.Start(accounts: 5);
        var node = world.Node(options => options.CachedClients = 2);

        foreach (var did in world.Dids) await world.SignIn(node, did);
        foreach (var did in world.Dids)
        {
            using var response = await node.Sessions.Send(did, "com.atproto.server.getSession", HttpMethod.Get, 64 * 1024, ct: Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        Assert.Equal(2, node.Sessions.ClientsHeld);
    }

    [Fact]
    public async Task A_failed_send_forgets_its_client_and_the_next_send_builds_another()
    {
        await using var world = await SessionWorld.Start(accounts: 1);
        var did = world.Dids[0];
        var node = world.Node();
        await world.SignIn(node, did);
        Assert.Equal(1, node.Sessions.ClientsHeld);

        world.Pds.DropXrpc = true;
        await Assert.ThrowsAsync<HttpRequestException>(() => node.Sessions.Send(did, "com.atproto.server.getSession", HttpMethod.Get, 64 * 1024, ct: Ct));

        Assert.Equal(0, node.Sessions.ClientsHeld);
        world.Pds.DropXrpc = false;
        using var response = await node.Sessions.Send(did, "com.atproto.server.getSession", HttpMethod.Get, 64 * 1024, ct: Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, node.Sessions.ClientsHeld);
    }
}
