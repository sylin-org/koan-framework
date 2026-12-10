using Koan.Communication.Runtime;
using Koan.Data.Core;
using static Koan.Communication.AdapterSurface.Support.BurstFixtures;

namespace Koan.Communication.AdapterSurface.Support;

/// <summary>Starts the real host an adapter's communication specs run in; the conformance and saturation bases share it.</summary>
public static class CommunicationHosting
{
    /// <summary>Starts a real Koan host with the adapter composed, then applies the fact's own configuration.</summary>
    public static Task<IntegrationHost> Start<TState>(
        Func<KoanIntegrationHost.Builder, KoanIntegrationHost.Builder> prepare,
        Action<IServiceCollection> compose,
        TState state,
        CancellationToken ct,
        Action<IServiceCollection>? configure = null)
        where TState : class
        => prepare(KoanIntegrationHost.Configure()
                .WithEnvironment("Test")
                .WithSetting("Koan:Application:Code", $"kit-{Guid.CreateVersion7():n}"))
            .ConfigureServices(services =>
            {
                services.AddSingleton(state);
                services.AddKoan();
                compose(services);
                configure?.Invoke(services);
            })
            .Start(ct);

    /// <summary>Creates the tenant's registry row: ARCH-0156 admits a signed delivery only for a tenant the receiver knows.</summary>
    public static Task EnsureTenant(string id, CancellationToken ct)
        => new Koan.Tenancy.TenantRecord { Id = id, Name = id }.Save(ct);

    /// <summary>Skips the fact unless the adapter under test carries <paramref name="lane"/> (messaging spec 9).</summary>
    public static void RequireLane(IntegrationHost host, string adapterId, CommunicationLane lane)
    {
        var carrier = host.Services.GetRequiredService<CommunicationRouter>().For(lane).Adapter.Profile.Id;
        if (carrier != adapterId)
            Assert.Skip($"'{adapterId}' does not carry {lane}; '{carrier}' does.");
    }
}

/// <summary>Raises a burst of <see cref="BurstOrder"/> events a page at a time and waits for every settlement.</summary>
public static class BurstRaiser
{
    public const int PageSize = 100;

    public static async Task<EventSettlement[]> RaiseInPages<TEvent>(int rows, CancellationToken ct)
        where TEvent : class
    {
        var acceptances = new List<EventAcceptance>(rows / PageSize + 1);
        for (var start = 0; start < rows; start += PageSize)
        {
            var count = Math.Min(PageSize, rows - start);
            var page = Enumerable.Range(start, count).Select(static value => new BurstOrder { Value = value }).ToArray();
            acceptances.Add(await page.Events.Raise<TEvent>(ct));
        }

        return await Task.WhenAll(acceptances.Select(acceptance => acceptance.WaitForSettlement(ct)))
            .WaitAsync(TimeSpan.FromMinutes(2), ct);
    }
}
