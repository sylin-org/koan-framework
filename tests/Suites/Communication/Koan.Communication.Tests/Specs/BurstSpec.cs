using System.Diagnostics;
using Koan.Communication.Tests.Support;
using static Koan.Communication.AdapterSurface.Support.BurstFixtures;
using Koan.Communication.AdapterSurface.Support;

namespace Koan.Communication.Tests.Specs;

/// <summary>
/// A handler that keeps up on average never loses a delivery, however large the burst: a group's backlog is bounded
/// by memory, not by a count.
/// </summary>
public sealed class BurstSpec
{
    private const int PageSize = 100;

    [Fact]
    public async Task A_stalled_group_fails_past_its_budget_while_another_group_receives_every_row_in_order()
    {
        const int rows = 2_000;
        var ct = TestContext.Current.CancellationToken;
        var state = new BurstState();
        await using var host = await CommunicationTestHost.Start(
            state,
            ct,
            services => services.Configure<CommunicationOptions>(options => options.InProcessBacklogBytes = 256 * 1024));
        using var hostScope = AppHost.PushScope(host.Services);
        try
        {
            var acceptances = new List<EventAcceptance>();
            for (var start = 0; start < rows; start += PageSize)
            {
                acceptances.Add(await Page(start).Events.Raise<StalledBurst>(ct));
                if (start == 0) await state.Stalled.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
                var through = start + PageSize;
                await WaitUntil(() => state.Tallied.Count == through, ct);
            }

            state.Release.TrySetResult(true);
            var settlements = await Task.WhenAll(acceptances.Select(acceptance => acceptance.WaitForSettlement(ct)))
                .WaitAsync(TimeSpan.FromMinutes(1), ct);

            var expected = settlements.Sum(static settlement => settlement.Expected);
            var delivered = settlements.Sum(static settlement => settlement.Delivered);
            var failed = settlements.Sum(static settlement => settlement.Failed);
            var overflowed = settlements.Sum(static settlement => settlement.Overflowed);
            expected.Should().Be(2 * rows);
            overflowed.Should().BePositive();
            failed.Should().Be(overflowed);
            (delivered + failed).Should().Be(expected);
            state.Tallied.Should().Equal(Enumerable.Range(0, rows));
            state.Received.Should().Equal(Enumerable.Range(0, (int)(delivered - rows)));
        }
        finally
        {
            state.Release.TrySetResult(true);
        }
    }

    private static BurstOrder[] Page(int start)
        => Enumerable.Range(start, PageSize).Select(static value => new BurstOrder { Value = value }).ToArray();

    private static async Task WaitUntil(Func<bool> condition, CancellationToken ct)
    {
        using var bound = CancellationTokenSource.CreateLinkedTokenSource(ct);
        bound.CancelAfter(TimeSpan.FromSeconds(30));
        while (!condition())
            await Task.Delay(TimeSpan.FromMilliseconds(20), bound.Token);
    }
}
