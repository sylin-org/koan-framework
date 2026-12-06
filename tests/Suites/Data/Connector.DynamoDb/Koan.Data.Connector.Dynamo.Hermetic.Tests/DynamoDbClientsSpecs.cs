using AwesomeAssertions;
using Koan.Aws.Shared;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Connector.DynamoDb.Infrastructure;
using Koan.Data.Connector.DynamoDb.Runtime;
using Xunit;

namespace Koan.Data.Connector.DynamoDb.Tests;

public sealed class DynamoDbClientsSpecs
{
    [Fact]
    public async Task Concurrent_gets_for_same_route_share_one_client_without_blocking_under_hold_gate()
    {
        await using var clients = new DynamoDbClients();
        var route = RouteFor(9297);

        using var start = new ManualResetEventSlim(false);
        var tasks = Enumerable.Range(0, 8)
            .Select(_ => Task.Run(() =>
            {
                start.Wait();
                return clients.Get(route);
            }))
            .ToArray();

        start.Set();
        var resolved = await Task.WhenAll(tasks);

        resolved.Distinct().Should().ContainSingle();
    }

    [Fact]
    public async Task Exceeding_maximum_distinct_clients_rejects_and_disposes_cleanly()
    {
        await using var clients = new DynamoDbClients();

        for (var i = 0; i < Constants.Limits.MaximumClients; i++)
        {
            _ = clients.Get(RouteFor(9300 + i));
        }

        Action overflow = () => _ = clients.Get(RouteFor(9300 + Constants.Limits.MaximumClients));
        overflow.Should().Throw<InvalidOperationException>()
            .WithMessage($"*{Constants.Limits.MaximumClients}*");
    }

    [Fact]
    public async Task Disposed_client_pool_is_idempotent_and_rejects_further_gets()
    {
        var clients = new DynamoDbClients();
        var route = RouteFor(9298);
        _ = clients.Get(route);

        await clients.DisposeAsync();
        await clients.DisposeAsync();

        Action afterDispose = () => _ = clients.Get(route);
        afterDispose.Should().Throw<ObjectDisposedException>();
    }

    private static DynamoDbRoute RouteFor(int port) => new(
        $"Source{port}",
        AwsRoute.Create($"https://127.0.0.1:{port}", "access", "secret", "us-east-1", null),
        Constants.Origins.Configured,
        "koan",
        100,
        DataSourcePlan.Default);
}
