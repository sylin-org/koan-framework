using Koan.Core.Routes;

namespace Koan.Core.Tests.Routes;

/// <summary>One holder per route (core 5.4): opened once, lent for a scope or held for the host's life.</summary>
public sealed class RouteHolderSpec
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_route_is_opened_once_for_every_caller()
    {
        var opened = 0;
        await using var holder = new RouteHolder<Client>(async (route, ct) =>
        {
            Interlocked.Increment(ref opened);
            await Task.Delay(50, ct);
            return new Client(route);
        });

        var leases = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => holder.Rent(" redis:6379 ", Ct).AsTask()));
        try
        {
            opened.Should().Be(1);
            leases.Select(lease => lease.Value).Distinct().Should().ContainSingle()
                .Which.Route.Should().Be("redis:6379");
        }
        finally
        {
            foreach (var lease in leases) await lease.DisposeAsync();
        }
    }

    [Fact]
    public async Task A_held_route_lives_until_the_holder_is_disposed()
    {
        var holder = new RouteHolder<Client>((route, _) => ValueTask.FromResult(new Client(route)));

        var held = holder.Hold("a");
        holder.Hold(" a ").Should().BeSameAs(held);
        held.Disposed.Should().BeFalse();

        await holder.DisposeAsync();

        held.Disposed.Should().BeTrue();
        FluentActions.Invoking(() => holder.Hold("a")).Should().Throw<ObjectDisposedException>();
    }

    [Fact]
    public async Task Held_routes_are_bounded_with_a_correction()
    {
        await using var holder = new RouteHolder<Client>((route, _) => ValueTask.FromResult(new Client(route)), capacity: 2);
        holder.Hold("a");
        holder.Hold("b");

        FluentActions.Invoking(() => holder.Hold("c")).Should().Throw<InvalidOperationException>()
            .WithMessage("*Consolidate the configured routes*");
    }

    [Fact]
    public async Task A_failed_open_is_not_kept()
    {
        var attempts = 0;
        await using var holder = new RouteHolder<Client>((route, _) =>
            ++attempts == 1 ? throw new InvalidOperationException("down") : ValueTask.FromResult(new Client(route)));

        var first = async () => await holder.Rent("a", Ct);
        await first.Should().ThrowAsync<InvalidOperationException>();
        await using var lease = await holder.Rent("a", Ct);

        lease.Value.Route.Should().Be("a");
        attempts.Should().Be(2);
    }

    private sealed class Client(string route) : IDisposable
    {
        public string Route { get; } = route;
        public bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }
}
