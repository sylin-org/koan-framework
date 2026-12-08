namespace Koan.Communication.Tests.Support;

internal static class CommunicationTestHost
{
    /// <param name="declare">Business declarations made while the host composes (<c>AddKoan(declare)</c>), the only
    /// window in which a gateway registration is accepted; <paramref name="configure"/> runs after composition.</param>
    public static Task<IntegrationHost> Start<TState>(
        TState state,
        CancellationToken ct,
        Action<IServiceCollection>? configure = null,
        Action? declare = null)
        where TState : class
        => KoanIntegrationHost.Configure()
            .WithEnvironment("Test")
            .ConfigureServices(services =>
            {
                services.AddSingleton(state);
                if (declare is null) services.AddKoan(); else services.AddKoan(declare);
                configure?.Invoke(services);
            })
            .Start(ct);
}
