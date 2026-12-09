using Koan.Communication.AdapterSurface.Support;
using static Koan.Communication.AdapterSurface.Support.BurstFixtures;

namespace Koan.Communication.AdapterSurface;

/// <summary>
/// The messaging layer's volume specs (TEST-0004 Saturation tier): a burst far larger than any count bound reaches a
/// handler in full and in order. An adapter's Saturation project derives this once and names its adapter; its Contract
/// suite derives <see cref="CommunicationAdapterConformance"/> and proves the same claim past one page.
/// </summary>
public abstract class CommunicationAdapterSaturation
{
    private const int Rows = 20_000;

    /// <summary>The adapter id the host elects.</summary>
    protected abstract string AdapterId { get; }

    /// <summary>Brings the adapter under test into the host. The default composes nothing beyond <c>AddKoan()</c>.</summary>
    protected virtual void Compose(IServiceCollection services) { }

    /// <summary>The settings the adapter under test needs in every host, such as its route.</summary>
    protected virtual KoanIntegrationHost.Builder Prepare(KoanIntegrationHost.Builder host) => host;

    [Fact(DisplayName = "Communication/saturation: a twenty-thousand-row burst reaches a handler that does nothing in full and in order")]
    public async Task A_twenty_thousand_row_burst_reaches_a_handler_that_does_nothing_in_full_and_in_order()
        => await RunBurst<Burst>();

    [Fact(DisplayName = "Communication/saturation: a twenty-thousand-row burst reaches a one-millisecond handler in full and in order")]
    public async Task A_twenty_thousand_row_burst_reaches_a_one_millisecond_handler_in_full_and_in_order()
        => await RunBurst<SlowBurst>();

    private async Task RunBurst<TEvent>()
        where TEvent : class
    {
        var ct = TestContext.Current.CancellationToken;
        var state = new BurstState();
        await using var host = await CommunicationHosting.Start(Prepare, Compose, state, ct);
        CommunicationHosting.RequireLane(host, AdapterId, CommunicationLane.Events);
        using var hostScope = AppHost.PushScope(host.Services);

        var settlements = await BurstRaiser.RaiseInPages<TEvent>(Rows, ct);

        settlements.Sum(static settlement => settlement.Delivered).Should().Be(Rows);
        settlements.Sum(static settlement => settlement.Failed).Should().Be(0);
        state.Received.Should().Equal(Enumerable.Range(0, Rows));
    }
}
