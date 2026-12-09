using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Core.Naming;
using Koan.Core.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core;
using Koan.Testing;
using Koan.Testing.Containers;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Koan.Data.AdapterSurface.TestKit;

/// <summary>
/// Data's single conformance class (data §9, ARCH-0151). Derives core's <see cref="AdapterConformance"/> and holds every
/// mandate spec, AODB isolation spec, and capability spec as test methods. Every record store's test project derives
/// this class once and supplies only its backend fixture hooks: no capability flags, no separate base classes, and no
/// skips for missing capabilities.
/// </summary>
public abstract partial class DataAdapterConformance<TFixture> : AdapterConformance
    where TFixture : KoanContainerFixture
{
    private const string DefaultSourceNodeId = "data:default";

    protected TFixture Fixture { get; }
    protected ITestOutputHelper Output { get; }

    protected DataAdapterConformance(TFixture fixture, ITestOutputHelper output)
    {
        Fixture = fixture ?? throw new ArgumentNullException(nameof(fixture));
        Output = output ?? throw new ArgumentNullException(nameof(output));
    }

    /// <inheritdoc />
    protected sealed override string Node => DefaultSourceNodeId;

    /// <summary>
    /// Follows <c>data:default</c> to the elected physical source node (<c>data:&lt;adapter&gt;:Default:&lt;hash&gt;</c>)
    /// so core's <see cref="AdapterConformance.ProbeContract"/>, <see cref="AdapterConformance.SecretRedaction"/>, and
    /// <see cref="AdapterConformance.HostClock"/> inspect the live adapter source node.
    /// </summary>
    protected override AdapterNode? ResolveNode(AdapterGraph graph)
    {
        if (!graph.TryGetNode(DefaultSourceNodeId, out var anchor)) return null;
        foreach (var dep in anchor.Declaration.Dependencies)
        {
            if (dep.NodeId is { } id && graph.TryGetNode(id, out var physical)) return physical;
        }
        return anchor;
    }

    /// <summary>
    /// Adapter-specific configuration mapping <see cref="SourceA"/> and <see cref="SourceB"/> to distinct physical
    /// stores on the fixture's backend (same engine, different database/file/keyspace/index). Keys are under
    /// <c>Koan:Data:Sources:{conformance_a|conformance_b}:*</c>.
    /// </summary>
    protected abstract IEnumerable<KeyValuePair<string, string?>> RoutedSourceSettings();

    /// <summary>
    /// Points the adapter under test at <paramref name="port"/> on loopback with <paramref name="credential"/> for core
    /// probe, secret-redaction, host-clock, and failure-classification specs. File or memory stores without a network
    /// endpoint configure an isolated location from <see cref="KoanContainerFixture.SettingsForBoot"/>.
    /// </summary>
    protected abstract void Point(KoanIntegrationHost.Builder host, int port, string credential);

    /// <summary>
    /// Points the adapter at an unreachable target for <see cref="AdapterConformance.ProbeContract"/>,
    /// <see cref="AdapterConformance.SecretRedaction"/>, and <see cref="FailureClassification_classifies_conflicts_and_unreachable_store"/>.
    /// Defaults to <see cref="Point"/> for network stores; local-path stores override this to configure an inaccessible path.
    /// </summary>
    protected virtual void PointUnreachable(KoanIntegrationHost.Builder host, int port, string credential)
        => Point(host, port, credential);

    /// <summary>
    /// Drops a legacy global unique index reported during migration when <see cref="IIndexStore"/> is tested on stores
    /// that enforce unique constraints. Default is a no-op for stores without native unique indexes.
    /// </summary>
    protected virtual Task DropReportedIndex(IReadOnlyDictionary<string, object?> report) => Task.CompletedTask;

    /// <inheritdoc />
    protected sealed override void Configure(KoanIntegrationHost.Builder host, int port, string credential)
        => Point(host, port, credential);

    /// <inheritdoc />
    protected sealed override void ConfigureUnreachable(KoanIntegrationHost.Builder host, int port, string credential)
        => PointUnreachable(host, port, credential);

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

    /// <summary>
    /// Returns the fixture's shared default <see cref="IntegrationHost"/> without booting a fresh host.
    /// Callers must push <see cref="IntegrationHost.Enter"/> synchronously inside their own async frame
    /// so <see cref="AppHost.Current"/> flows into every awaited data call.
    /// </summary>
    protected Task<IntegrationHost> SharedHost()
        => Fixture.GetOrStartDefaultHost(TestContext.Current.CancellationToken);

    /// <summary>Boots a real Koan host over the fixture's settings.</summary>
    protected Task<BoundHost> Boot() => BootCore(Fixture.SettingsForBoot(), null, null);

    /// <summary>Boots a real Koan host running <paramref name="declare"/> inside <c>AddKoan(...)</c> composition.</summary>
    protected Task<BoundHost> Boot(Action declare)
    {
        ArgumentNullException.ThrowIfNull(declare);
        return BootCore(Fixture.SettingsForBoot(), declare, null);
    }

    /// <summary>Boots a real Koan host and applies <paramref name="configure"/> after <c>AddKoan()</c>.</summary>
    protected Task<BoundHost> Boot(Action<IServiceCollection>? configure)
        => BootCore(Fixture.SettingsForBoot(), null, configure);

    /// <summary>Boots a real Koan host whose composition runs <paramref name="declare"/> via the typed builder.</summary>
    protected Task<BoundHost> Boot(Action<KoanApplicationBuilder> declare)
    {
        ArgumentNullException.ThrowIfNull(declare);
        return BootTyped(Fixture.SettingsForBoot(), declare, null);
    }

    /// <summary>Boots with both composition-owned declarations and post-composition services.</summary>
    protected Task<BoundHost> Boot(Action declare, Action<IServiceCollection> configure)
    {
        ArgumentNullException.ThrowIfNull(declare);
        ArgumentNullException.ThrowIfNull(configure);
        return BootCore(Fixture.SettingsForBoot(), declare, configure);
    }

    /// <summary>Boots with extra settings merged over the fixture's settings (later keys win).</summary>
    protected Task<BoundHost> Boot(
        IEnumerable<KeyValuePair<string, string?>> extraSettings,
        Action<IServiceCollection>? configure = null)
        => BootCore(Merged(extraSettings), null, configure);

    /// <summary>Boots with extra settings merged over the fixture's and <paramref name="declare"/> run through the typed builder.</summary>
    protected Task<BoundHost> Boot(IEnumerable<KeyValuePair<string, string?>> extraSettings, Action<KoanApplicationBuilder> declare)
    {
        ArgumentNullException.ThrowIfNull(declare);
        return BootTyped(Merged(extraSettings), declare, null);
    }

    /// <summary>Boots with extra settings merged over the fixture's and <paramref name="declare"/> run inside composition.</summary>
    protected Task<BoundHost> Boot(IEnumerable<KeyValuePair<string, string?>> extraSettings, Action declare)
    {
        ArgumentNullException.ThrowIfNull(declare);
        return BootCore(Merged(extraSettings), declare, null);
    }

    private Dictionary<string, string?> Merged(IEnumerable<KeyValuePair<string, string?>> extraSettings)
    {
        var settings = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var kv in Fixture.SettingsForBoot()) settings[kv.Key] = kv.Value;
        foreach (var kv in extraSettings) settings[kv.Key] = kv.Value;
        return settings;
    }

    private async Task<BoundHost> BootTyped(
        IEnumerable<KeyValuePair<string, string?>> settings,
        Action<KoanApplicationBuilder> declare,
        Action<IServiceCollection>? configure)
        => new(await ConformanceHosting.StartTyped(settings, declare, configure, TestContext.Current.CancellationToken).ConfigureAwait(false));

    private async Task<BoundHost> BootCore(
        IEnumerable<KeyValuePair<string, string?>> settings,
        Action? declare,
        Action<IServiceCollection>? configure)
        => new(await ConformanceHosting.Start(settings, declare, configure, TestContext.Current.CancellationToken).ConfigureAwait(false));

    /// <summary>
    /// Resolves bound capabilities for <typeparamref name="TEntity"/> from the repository resolved by
    /// <see cref="IDataService"/> in <paramref name="services"/>.
    /// </summary>
    protected static DataCapabilities ResolveCapabilities<TEntity, TKey>(IServiceProvider services)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
        => ConformanceHosting.ResolveCapabilities<TEntity, TKey>(services);

    /// <summary>Hides the store's optional capabilities so the framework fallback paths run (<see cref="OptionalCapabilityHiding"/>).</summary>
    protected static void HideOptionalStoreCapabilities(IServiceCollection services) => OptionalCapabilityHiding.Apply(services);

    /// <summary>A reflective Koan host whose flow scope isolates <see cref="AppHost.Current"/> per async test.</summary>
    protected sealed class BoundHost : DataBoundHost
    {
        internal BoundHost(IntegrationHost host) : base(host) { }
    }
}
