using System;
using System.Threading.Tasks;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Data.Core;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Testing.Containers;

/// <summary>
/// ARCH-0091 base for engine integration specs. Injects the assembly-shared container fixture
/// (<typeparamref name="TFixture"/>) and provides the three things every connector spec needs:
/// a fail-closed backing-store guard, a real reflective <c>AddKoan()</c> boot bound to the ambient host
/// (ARCH-0079), and a per-call isolation partition lease (ARCH-0091 Decision 4).
/// </summary>
/// <remarks>
/// Specs run sequentially within an engine assembly because <see cref="AppHost.Current"/> is a
/// process-default ambient owned by each booted host. <see cref="BoundHost"/> delegates that
/// ownership to Koan's generic-host binder; engines parallelize across processes (each test project
/// is its own xUnit v3 executable).
/// </remarks>
public abstract class KoanDataSpec<TFixture> where TFixture : KoanContainerFixture
{
    protected TFixture Fixture { get; }
    protected ITestOutputHelper Output { get; }

    protected KoanDataSpec(TFixture fixture, ITestOutputHelper output)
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

    /// <summary>
    /// Boot a real Koan host over the fixture's settings via the ARCH-0079 reflective host. Koan's
    /// generic-host binder owns the ambient <see cref="AppHost.Current"/> binding so the static
    /// <c>Entity&lt;T&gt;</c> API resolves. Disposing (via <c>await using</c>) stops the host and releases
    /// that owner-checked binding.
    /// </summary>
    protected Task<BoundHost> Boot() => BootCore(Fixture.SettingsForBoot(), null, null);

    /// <summary>
    /// Boot a real Koan host and run <paramref name="declare"/> inside the owning <c>AddKoan(...)</c> composition.
    /// Use this for host-owned declarations; use the service-collection overload for ordinary post-composition DI.
    /// </summary>
    protected Task<BoundHost> Boot(Action declare)
    {
        ArgumentNullException.ThrowIfNull(declare);
        return BootCore(Fixture.SettingsForBoot(), declare, null);
    }

    /// <summary>
    /// Boot a real Koan host (as <see cref="Boot()"/>) and additionally apply <paramref name="configure"/> to the
    /// service collection AFTER <c>AddKoan()</c> — so a spec can register a fake contributor (e.g. an
    /// <c>IReadFilterContributor</c>, DATA-0106) into the real boot's DI without a bespoke fixture.
    /// </summary>
    protected Task<BoundHost> Boot(Action<IServiceCollection>? configure) =>
        BootCore(Fixture.SettingsForBoot(), null, configure);

    /// <summary>
    /// Boot a real Koan host whose composition runs <paramref name="declare"/> through the typed application builder, so
    /// a spec can declare what <c>AddKoan(koan => ...)</c> declares (an explicit Data map, for example).
    /// </summary>
    protected Task<BoundHost> Boot(Action<KoanApplicationBuilder> declare)
    {
        ArgumentNullException.ThrowIfNull(declare);
        return BootTyped(Fixture.SettingsForBoot(), declare);
    }

    private async Task<BoundHost> BootTyped(
        IEnumerable<System.Collections.Generic.KeyValuePair<string, string?>> settings,
        Action<KoanApplicationBuilder> declare)
    {
        var host = await KoanIntegrationHost.Configure()
            .WithSettings(settings)
            .ConfigureServices(services => services.AddKoan(declare))
            .Start(TestContext.Current.CancellationToken)
            .ConfigureAwait(false);
        return new BoundHost(host);
    }

    /// <summary>Boots with both composition-owned declarations and ordinary post-composition services.</summary>
    protected Task<BoundHost> Boot(Action declare, Action<IServiceCollection> configure)
    {
        ArgumentNullException.ThrowIfNull(declare);
        ArgumentNullException.ThrowIfNull(configure);
        return BootCore(Fixture.SettingsForBoot(), declare, configure);
    }

    /// <summary>
    /// Boot a real Koan host (as <see cref="Boot()"/>) with <paramref name="extraSettings"/> merged OVER the
    /// fixture's settings — e.g. extra routed data sources for an AODB Database-mode conformance cell. Later keys win.
    /// </summary>
    protected Task<BoundHost> Boot(
        IEnumerable<System.Collections.Generic.KeyValuePair<string, string?>> extraSettings,
        Action<IServiceCollection>? configure = null)
    {
        var settings = new System.Collections.Generic.Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var kv in Fixture.SettingsForBoot()) settings[kv.Key] = kv.Value;
        foreach (var kv in extraSettings) settings[kv.Key] = kv.Value;

        return BootCore(settings, null, configure);
    }

    private async Task<BoundHost> BootCore(
        IEnumerable<System.Collections.Generic.KeyValuePair<string, string?>> settings,
        Action? declare,
        Action<IServiceCollection>? configure)
    {
        var host = await KoanIntegrationHost.Configure()
            .WithSettings(settings)
            .ConfigureServices(services =>
            {
                if (declare is null) services.AddKoan();
                else services.AddKoan(declare);
                configure?.Invoke(services);
            })
            .Start(TestContext.Current.CancellationToken)
            .ConfigureAwait(false);
        return new BoundHost(host);
    }

    /// <summary>A fresh, unique partition name for this spec (engine-prefixed, GUID v7) for data isolation.</summary>
    protected string NewPartition(string? label = null)
    {
        var suffix = label is null ? string.Empty : $"-{label}";
        return $"{Fixture.Engine}-{Guid.CreateVersion7():n}{suffix}";
    }

    /// <summary>Lease a partition as the ambient scope so the static <c>Entity&lt;T&gt;</c> API targets it.</summary>
    protected static IDisposable Lease(string partition) => EntityContext.Partition(partition);

    /// <summary>A reflective Koan host whose flow scope isolates <see cref="AppHost.Current"/> per async test.</summary>
    protected sealed class BoundHost : IAsyncDisposable
    {
        private readonly IntegrationHost _host;
        private readonly IDisposable _scope;

        internal BoundHost(IntegrationHost host)
        {
            _host = host;
            _scope = host.Enter();
        }

        public IServiceProvider Services => _host.Services;

        public async ValueTask DisposeAsync()
        {
            _scope.Dispose();
            await _host.DisposeAsync().ConfigureAwait(false);
        }
    }
}
