using Koan.Communication.Tests.Support;
using static Koan.Communication.AdapterSurface.Support.IndependenceFixtures;
using Koan.Communication.AdapterSurface.Support;

namespace Koan.Communication.Tests.Specs;

public sealed class BindingIndependenceSpec
{
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Raise_returns_promptly_while_a_subscriptions_backlog_is_over_budget_and_settles_that_overflow_as_failed()
    {
        var ct = TestContext.Current.CancellationToken;
        var state = new IndependenceState();
        await using var host = await CommunicationTestHost.Start(
            state,
            ct,
            services => services.Configure<CommunicationOptions>(options => options.InProcessBacklogBytes = 1));
        using var hostScope = AppHost.PushScope(host.Services);
        try
        {
            await new CrowdOrder { Name = "1" }.Events.Raise<Jammed>(ct);
            await state.Stalled.Task.WaitAsync(Bound, ct);
            var queued = await new CrowdOrder { Name = "2" }.Events.Raise<Jammed>(ct);

            var raise = new CrowdOrder { Name = "3" }.Events.Raise<Jammed>(ct);
            var finished = await Task.WhenAny(raise, Task.Delay(Bound, ct));

            finished.Should().BeSameAs(raise, "a subscription's backlog never makes the raiser wait");
            var overflowed = await raise;
            overflowed.Accepted.Should().Be(1);
            overflowed.SubscriptionGroups.Should().Be(1);
            var settlement = await overflowed.WaitForSettlement(ct).WaitAsync(Bound, ct);
            settlement.Expected.Should().Be(1);
            settlement.Delivered.Should().Be(0);
            settlement.Failed.Should().Be(1);
            settlement.Overflowed.Should().Be(1);
            settlement.Succeeded.Should().BeFalse();

            state.Release.TrySetResult(true);
            (await queued.WaitForSettlement(ct).WaitAsync(Bound, ct)).Delivered.Should().Be(1);
            state.Observations.Should().Equal("jam:1", "jam:2");
        }
        finally
        {
            state.Release.TrySetResult(true);
        }
    }
}
