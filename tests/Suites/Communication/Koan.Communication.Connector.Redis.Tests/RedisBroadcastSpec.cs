using Koan.Communication.Adapters;
using Koan.Communication.Runtime;
using Koan.Communication.Signals;
using Koan.Core.Nodes;

namespace Koan.Communication.Connector.Redis.Tests;

/// <summary>
/// Messaging 7: Redis carries FrameworkBroadcasts to every node of the mesh while the shared backend has a route, and
/// without one offers nothing, so the built-in floor carries them.
/// </summary>
public sealed class RedisBroadcastSpec(RedisFixture redis) : IClassFixture<RedisFixture>
{
    [Fact]
    public async Task A_broadcast_reaches_every_node_of_the_mesh()
    {
        var ct = TestContext.Current.CancellationToken;
        var mesh = "redis-nodes-" + Guid.NewGuid().ToString("N");
        var first = new Heard();
        var second = new Heard();
        await using var a = await Start(mesh, first, redis.ConnectionString, ct);
        await using var b = await Start(mesh, second, redis.ConnectionString, ct);
        foreach (var host in new[] { a, b })
            await host.Services.GetRequiredService<AdapterGraph>().Node("communication:redis").Ready(ct);

        a.Services.GetRequiredService<IFrameworkSignalPublisher>().TryBroadcast(new Ping("all")).Should().BeTrue();

        (await first.Value.Task.WaitAsync(TimeSpan.FromSeconds(30), ct)).Should().Be("all");
        (await second.Value.Task.WaitAsync(TimeSpan.FromSeconds(30), ct)).Should().Be("all");
    }

    [Fact]
    public async Task Without_a_route_it_offers_nothing_and_the_floor_carries_broadcasts()
    {
        var ct = TestContext.Current.CancellationToken;
        var heard = new Heard();
        await using var host = await Start("redis-unrouted-" + Guid.NewGuid().ToString("N"), heard, route: null, ct);

        host.Services.GetRequiredService<CommunicationRouter>().For(CommunicationLane.FrameworkBroadcasts).Adapter.Profile.Id
            .Should().NotBe("redis");
        host.Services.GetRequiredService<IFrameworkSignalPublisher>().TryBroadcast(new Ping("local")).Should().BeTrue();
        (await heard.Value.Task.WaitAsync(TimeSpan.FromSeconds(30), ct)).Should().Be("local");
    }

    private static Task<IntegrationHost> Start(string mesh, Heard heard, string? route, CancellationToken ct)
    {
        var host = KoanIntegrationHost.Configure()
            .WithEnvironment("Test")
            .WithSetting("Koan:Application:Code", mesh);
        host = route is null
            ? host.WithSetting("Koan:Redis:DisableAutoDetection", "true")
            : host.WithSetting("ConnectionStrings:Redis", route);
        return host
            .ConfigureServices(services =>
            {
                services.AddSingleton(heard);
                services.AddSingleton<PingHandler>();
                services.AddFrameworkBroadcast<Ping, PingHandler>();
                services.AddKoan();
            })
            .Start(ct);
    }

    internal readonly record struct Ping(string Value) : IFrameworkBroadcast<Ping>
    {
        public static string ContractId => "koan.tests.redis.ping@1";
    }

    internal sealed class PingHandler(Heard heard) : IHandleFrameworkBroadcast<Ping>
    {
        public ValueTask Handle(Ping signal, CancellationToken ct)
        {
            heard.Value.TrySetResult(signal.Value);
            return ValueTask.CompletedTask;
        }
    }

    internal sealed class Heard
    {
        public TaskCompletionSource<string> Value { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
