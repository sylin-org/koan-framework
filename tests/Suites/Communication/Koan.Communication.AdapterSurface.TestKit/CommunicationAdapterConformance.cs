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

    /// <summary>Starts a real Koan host with the adapter composed, then applies the fact's own configuration.</summary>
    protected Task<IntegrationHost> Start<TState>(
        TState state,
        CancellationToken ct,
        Action<IServiceCollection>? configure = null)
        where TState : class
        => KoanIntegrationHost.Configure()
            .WithEnvironment("Test")
            .ConfigureServices(services =>
            {
                services.AddSingleton(state);
                services.AddKoan();
                Compose(services);
                configure?.Invoke(services);
            })
            .Start(ct);
}
