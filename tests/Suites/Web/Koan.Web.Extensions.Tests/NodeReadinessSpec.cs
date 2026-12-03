using System.Net;
using System.Text.Json;
using AwesomeAssertions;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Core.Routes;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Web.Extensions.Tests;

/// <summary>ARCH-0151 §10: <c>/health/ready</c> names each node with its state and reason kind; a required node that cannot
/// serve makes the host unready, and a recheck after its route answers makes it ready again.</summary>
[Collection(RestEntityCollection.Name)]
public sealed class NodeReadinessSpec(RestEntityWebFactory fx)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Ready_names_an_unreachable_required_node_and_recovers_after_a_recheck()
    {
        var node = fx.Services.GetRequiredService<AdapterGraph>().Node(GatedStore.Id);
        await Until(() => node.Status.State == NodeState.Unavailable);

        var (status, body) = await Ready();
        status.Should().Be(HttpStatusCode.ServiceUnavailable, body.ToString());
        var reported = body.GetProperty("nodes").EnumerateArray()
            .Single(n => n.GetProperty("id").GetString() == GatedStore.Id);
        reported.GetProperty("state").GetString().Should().Be("unavailable");
        reported.GetProperty("reason").GetString().Should().Be(nameof(AdapterReason.Unreachable));

        GatedStore.Probe.Reachable = true;
        await node.Recheck(Ct);

        (status, body) = await Ready();
        status.Should().Be(HttpStatusCode.OK, body.ToString());
        body.GetProperty("nodes").EnumerateArray()
            .Single(n => n.GetProperty("id").GetString() == GatedStore.Id)
            .GetProperty("state").GetString().Should().Be("ready");
    }

    private async Task<(HttpStatusCode, JsonElement)> Ready()
    {
        using var response = await fx.Client.GetAsync("/health/ready", Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response.StatusCode, JsonDocument.Parse(text).RootElement.Clone());
    }

    private static async Task Until(Func<bool> condition)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (!condition()) await Task.Delay(TimeSpan.FromMilliseconds(10), timeout.Token);
    }
}

/// <summary>A required node of the shared host whose route answers only once the spec says so.</summary>
public static class GatedStore
{
    public const string Id = "spec:gated-store";

    public static SwitchProbe Probe { get; } = new();

    public static NodeDeclaration Declaration { get; } = new(Id, "spec")
    {
        Required = true,
        Route = "test://gated-store",
        Probe = Probe,
        Profile = new AdapterProfile { Timeout = TimeSpan.FromSeconds(5) }
    };

    public sealed class SwitchProbe : IAdapterProbe
    {
        public volatile bool Reachable;

        public ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
            => ValueTask.FromResult(Reachable
                ? ProbeResult.Reached("answered")
                : ProbeResult.Failed(AdapterReason.Unreachable, $"Nothing answers at {route}.", "Start the store."));
    }
}
