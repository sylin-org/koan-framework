using Koan.Core;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Core;
using Koan.Testing.Containers;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Data.AdapterSurface.TestKit;

/// <summary>
/// Data's volume specs (TEST-0004 Saturation tier): behaviour at real size on a real backend. An adapter's Saturation
/// project derives this class once and supplies nothing else; its default Contract suite derives
/// <see cref="DataAdapterConformance{TFixture}"/> and never contains these. Every claim here that proves a boundary
/// (a parameter limit, a batch bound) is also proven at the boundary, at minimal cardinality, by a conformance spec
/// that declares the limit small (<c>Koan:Data:Relational:MaxParameters</c>); what remains here is the same claim at
/// the size no declared limit can stand in for.
/// </summary>
public abstract class DataAdapterSaturation<TFixture>
    where TFixture : KoanContainerFixture
{
    protected TFixture Fixture { get; }
    protected ITestOutputHelper Output { get; }

    protected DataAdapterSaturation(TFixture fixture, ITestOutputHelper output)
    {
        Fixture = fixture ?? throw new ArgumentNullException(nameof(fixture));
        Output = output ?? throw new ArgumentNullException(nameof(output));
    }

    /// <summary>Fail when fixture setup did not produce a usable backing store.</summary>
    protected void RequireBackingStore()
    {
        if (!Fixture.IsAvailable)
        {
            throw new InvalidOperationException(
                Fixture.Reason ?? $"{Fixture.Engine} backing store unavailable. Ensure fixture setup completed successfully.");
        }
    }

    /// <summary>A fresh, unique partition name for this spec (engine-prefixed, GUID v7) for data isolation.</summary>
    protected string NewPartition(string? label = null)
    {
        var suffix = label is null ? string.Empty : $"-{label}";
        return $"{Fixture.Engine}-{Guid.CreateVersion7():n}{suffix}";
    }

    /// <summary>Lease a partition as the ambient scope so the static <c>Entity&lt;T&gt;</c> API targets it.</summary>
    protected static IDisposable Lease(string partition) => EntityContext.Partition(partition);

    /// <summary>Returns the fixture's shared default host; callers push <c>Enter()</c> inside their own async frame.</summary>
    protected Task<IntegrationHost> SharedHost()
        => Fixture.GetOrStartDefaultHost(TestContext.Current.CancellationToken);

    /// <summary>Boots a real Koan host over the fixture's settings.</summary>
    protected async Task<DataBoundHost> Boot()
        => new(await ConformanceHosting.Start(Fixture.SettingsForBoot(), null, null, TestContext.Current.CancellationToken).ConfigureAwait(false));

    /// <summary>Boots a real Koan host running <paramref name="declare"/> inside <c>AddKoan(...)</c> composition.</summary>
    protected async Task<DataBoundHost> Boot(Action declare)
    {
        ArgumentNullException.ThrowIfNull(declare);
        return new(await ConformanceHosting.Start(Fixture.SettingsForBoot(), declare, null, TestContext.Current.CancellationToken).ConfigureAwait(false));
    }

    /// <summary>Boots a real Koan host whose composition runs <paramref name="declare"/> via the typed builder.</summary>
    protected async Task<DataBoundHost> Boot(Action<KoanApplicationBuilder> declare)
    {
        ArgumentNullException.ThrowIfNull(declare);
        return new(await ConformanceHosting.StartTyped(Fixture.SettingsForBoot(), declare, null, TestContext.Current.CancellationToken).ConfigureAwait(false));
    }

    /// <summary>Boots a real Koan host and applies <paramref name="configure"/> after <c>AddKoan()</c>.</summary>
    protected async Task<DataBoundHost> Boot(Action<IServiceCollection> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        return new(await ConformanceHosting.Start(Fixture.SettingsForBoot(), null, configure, TestContext.Current.CancellationToken).ConfigureAwait(false));
    }

    [Fact(DisplayName = "DATA-0162/saturation: 70,000 ids are read and removed with and without a read scope")]
    public async Task LargeIdentitySets_reads_and_removes_beyond_parameter_limits()
    {
        RequireBackingStore();
        await using (await Boot(LargeIdentitySets.Declare))
        {
            await LargeIdentitySets.AssertUnscoped();
            await LargeIdentitySets.AssertScoped();
        }
    }

    [Fact(DisplayName = "DATA-0162/saturation: In and Nin over 70,000 values agree with Eq, member by member")]
    public async Task SetMembershipConvergence_at_large_sets()
    {
        RequireBackingStore();
        bool includeColumns;

        var probeHost = await SharedHost();
        using (probeHost.Enter())
        {
            includeColumns = ConformanceHosting.ResolveCapabilities<SetMemberDoc, Guid>(probeHost.Services).ColumnsLayout;
        }

        if (includeColumns)
        {
            // Typed-column Map<T> entries pin explicit physical table names and refuse ambient partitions.
            await using var host = await Boot(SetMembershipConvergence.Declare);
            await SetMembershipConvergence.AssertConverges(
                host.Services,
                offsetColumns: true,
                clockColumns: true,
                includeColumns: true,
                requirePushdown: false,
                includeLarge: true,
                onlyLarge: true);
        }
        else
        {
            var host = await SharedHost();
            using var hostScope = host.Enter();
            using var lease = Lease(NewPartition("set-membership-scale"));
            await SetMembershipConvergence.AssertConverges(
                host.Services,
                includeColumns: false,
                requirePushdown: false,
                includeLarge: true,
                onlyLarge: true);
        }

        await using var hiddenHost = await Boot(OptionalCapabilityHiding.Apply);
        using var hiddenLease = Lease(NewPartition("set-membership-scale-hidden"));
        await SetMembershipConvergence.AssertConverges(
            hiddenHost.Services,
            includeColumns: false,
            requirePushdown: false,
            includeLarge: true,
            onlyLarge: true);
    }

    [Fact(DisplayName = "DATA-0162/saturation: Has over 70,000 collection members agrees with per-member Has")]
    public async Task CollectionSetConvergence_at_large_sets()
    {
        RequireBackingStore();

        var host = await SharedHost();
        using (host.Enter())
        using (Lease(NewPartition("collection-set-scale")))
        {
            foreach (var note in await CollectionSetConvergence.AssertConverges(
                         host.Services,
                         doublesCompareExactly: true,
                         requirePushdown: false,
                         includeLarge: true,
                         onlyLarge: true))
            {
                Output.WriteLine(note);
            }
        }

        await using var hiddenHost = await Boot(OptionalCapabilityHiding.Apply);
        using var lease = Lease(NewPartition("collection-set-scale-hidden"));
        foreach (var note in await CollectionSetConvergence.AssertConverges(
                     hiddenHost.Services,
                     doublesCompareExactly: true,
                     requirePushdown: false,
                     includeLarge: true,
                     onlyLarge: true))
        {
            Output.WriteLine(note);
        }
    }
}
