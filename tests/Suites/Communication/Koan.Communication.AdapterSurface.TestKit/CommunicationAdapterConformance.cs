using Koan.Communication.Runtime;

namespace Koan.Communication.AdapterSurface;

/// <summary>
/// The messaging layer's conformance class (ARCH-0151, messaging spec 9): the transport and event semantics every
/// communication adapter must honor. An adapter's test project derives it once, names its adapter and assurance, and
/// composes the adapter into the host; the facts then run against that adapter. It derives core's conformance class,
/// whose specs run on the adapter's node (<c>communication:</c> and the adapter id).
/// </summary>
public abstract partial class CommunicationAdapterConformance : Koan.Testing.AdapterConformance
{
    /// <inheritdoc />
    protected sealed override string Node => "communication:" + AdapterId;

    /// <summary>
    /// Points the adapter at <paramref name="port"/> with <paramref name="credential"/> for core's specs. The default
    /// composes the adapter, for one that has no route.
    /// </summary>
    protected override void Configure(KoanIntegrationHost.Builder host, int port, string credential)
        => host.ConfigureServices(Compose);

    /// <summary>The adapter id the host elects and reports on acceptances.</summary>
    protected abstract string AdapterId { get; }

    /// <summary>The delivery assurance the adapter declares, as reported on acceptances and startup facts.</summary>
    protected abstract string AssuranceName { get; }

    /// <summary>Brings the adapter under test into the host. The default composes nothing beyond <c>AddKoan()</c>.</summary>
    protected virtual void Compose(IServiceCollection services) { }

    /// <summary>
    /// The settings the adapter under test needs in every host the kit starts, such as its route; the default adds none.
    /// Each host is its own mesh, so a broker shared by the facts carries no delivery from one to another.
    /// </summary>
    protected virtual KoanIntegrationHost.Builder Prepare(KoanIntegrationHost.Builder host) => host;

    /// <summary>Starts a real Koan host with the adapter composed, then applies the fact's own configuration.</summary>
    protected Task<IntegrationHost> Start<TState>(
        TState state,
        CancellationToken ct,
        Action<IServiceCollection>? configure = null)
        where TState : class
        => Prepare(KoanIntegrationHost.Configure()
                .WithEnvironment("Test")
                .WithSetting("Koan:Application:Code", $"kit-{Guid.CreateVersion7():n}"))
            .ConfigureServices(services =>
            {
                services.AddSingleton(state);
                services.AddKoan();
                Compose(services);
                configure?.Invoke(services);
            })
            .Start(ct);

    /// <summary>Whether the adapter on <paramref name="lane"/> reports handler settlement to the publisher.</summary>
    protected static bool Observable(IntegrationHost host, CommunicationLane lane = CommunicationLane.Transport)
        => host.Services.GetRequiredService<CommunicationRouter>().For(lane).Adapter.Profile.SettlementObservable;

    /// <summary>Skips the fact unless the adapter under test carries <paramref name="lane"/> (messaging spec 9).</summary>
    protected void RequireLane(IntegrationHost host, CommunicationLane lane)
    {
        var carrier = host.Services.GetRequiredService<CommunicationRouter>().For(lane).Adapter.Profile.Id;
        if (carrier != AdapterId)
            Assert.Skip($"'{AdapterId}' does not carry {lane}; '{carrier}' does.");
    }

    /// <summary>The longest a fact waits for a handler-side effect; a remote broker is slower than process memory.</summary>
    protected static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    /// <summary>Waits, at most <see cref="Patience"/>, until <paramref name="condition"/> holds.</summary>
    protected static async Task Until(Func<bool> condition, CancellationToken ct)
    {
        using var bound = CancellationTokenSource.CreateLinkedTokenSource(ct);
        bound.CancelAfter(Patience);
        while (!condition()) await Task.Delay(TimeSpan.FromMilliseconds(10), bound.Token);
    }
}
