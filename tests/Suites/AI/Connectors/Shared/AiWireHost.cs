using Koan.AI.Catalog;
using Koan.AI.Contracts.Sources;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Core.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Koan.AI.Connectors.Testing;

/// <summary>
/// A real <c>AddKoan()</c> generic host built from a settings dictionary, so a connector suite drives the <c>Ai</c>
/// facade (or <c>IAiPipeline</c>) against an <see cref="AiWireServer"/> purely by configuration, for example
/// <c>["Koan:Ai:OpenAI:BaseUrl"] = server.BaseUrl</c> and <c>["Koan:Ai:OpenAI:ApiKey"] = "sk-test-not-a-real-key"</c>.
/// </summary>
/// <remarks>
/// <para><c>Koan:Ai:AutoDiscoveryEnabled</c> defaults to <c>false</c> so no local engine joins the topology; a setting
/// in the dictionary wins. Settings are added last, so they override appsettings and environment variables. A
/// hermetic spec must still set the connector's <c>ApiKey</c> explicitly: connectors fall back to their key
/// environment variable when none is configured.</para>
/// <para>Starting the host attaches it as the process-default <c>AppHost</c>; <see cref="Enter"/> additionally pushes
/// it as the flow-scoped ambient provider, which concurrent hosts need. Call <see cref="Enter"/> synchronously in the
/// spec's own flow (an <c>AsyncLocal</c> change made inside an awaited helper does not flow back to its caller) and
/// dispose its result before disposing the host. <see cref="DisposeAsync"/> stops and disposes the host, which releases
/// the process-default attachment.</para>
/// </remarks>
public sealed class AiWireHost : IAsyncDisposable
{
    /// <summary>The host environment used when the caller names none.</summary>
    public const string DefaultEnvironment = "Test";

    private const string AutoDiscoveryKey = "Koan:Ai:AutoDiscoveryEnabled";
    private const string Disabled = "false";

    private IHost? _host;

    private AiWireHost(IHost host) => _host = host;

    /// <summary>The started host's service provider.</summary>
    public IServiceProvider Services => (_host ?? throw new ObjectDisposedException(nameof(AiWireHost))).Services;

    /// <summary>Builds and starts an <c>AddKoan()</c> host in the <see cref="DefaultEnvironment"/> environment.</summary>
    public static Task<AiWireHost> Start(IReadOnlyDictionary<string, string?> settings, CancellationToken cancellationToken = default)
        => Start(settings, DefaultEnvironment, configureServices: null, cancellationToken);

    /// <summary>Builds and starts an <c>AddKoan()</c> host.</summary>
    /// <param name="settings">Configuration entries, applied last.</param>
    /// <param name="environmentName">The host environment (for example <c>Development</c> or <c>Production</c>).</param>
    /// <param name="configureServices">Optional registrations made before <c>AddKoan()</c>, for example a pre-registered
    /// adapter singleton or a <c>TimeProvider</c>.</param>
    /// <param name="cancellationToken">Cancels startup.</param>
    public static async Task<AiWireHost> Start(
        IReadOnlyDictionary<string, string?> settings,
        string environmentName,
        Action<IServiceCollection>? configureServices,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentException.ThrowIfNullOrWhiteSpace(environmentName);

        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            Args = [],
            EnvironmentName = environmentName
        });
        builder.Logging.ClearProviders();

        var effective = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            [AutoDiscoveryKey] = Disabled
        };
        foreach (var (key, value) in settings)
        {
            effective[key] = value;
        }

        builder.Configuration.AddInMemoryCollection(effective);
        configureServices?.Invoke(builder.Services);
        builder.Services.AddKoan();

        var host = builder.Build();
        try
        {
            await host.StartAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            host.Dispose();
            throw;
        }

        return new AiWireHost(host);
    }

    /// <summary>Pushes this host as the flow-scoped ambient provider until the result is disposed. Call it
    /// synchronously in the spec method itself: <c>using var scope = host.Enter();</c>.</summary>
    public IDisposable Enter() => AppHost.PushScope(Services);

    /// <summary>Resolves a required service from the host.</summary>
    public T Get<T>() where T : notnull => Services.GetRequiredService<T>();

    /// <summary>The composed source <paramref name="id"/> as <c>Ai.Sources.All()</c> projects it, once its node has
    /// run: its node's status says whether it serves and, when not, why and what to change.</summary>
    public async Task<AiEndpointDescriptor> Source(string id, CancellationToken ct = default)
    {
        var node = Get<AdapterGraph>().Node(AiSourceSlot.NodeId(id));
        try
        {
            await node.Ready(ct).ConfigureAwait(false);
        }
        catch (Exception) when (!ct.IsCancellationRequested && !node.Status.Serves)
        {
        }

        using var scope = Enter();
        return Ai.Sources.All().Single(source => source.Id == id);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        var host = Interlocked.Exchange(ref _host, null);
        if (host is null)
        {
            return;
        }

        try
        {
            await host.StopAsync().ConfigureAwait(false);
        }
        finally
        {
            if (host is IAsyncDisposable asyncDisposable)
            {
                await asyncDisposable.DisposeAsync().ConfigureAwait(false);
            }
            else
            {
                host.Dispose();
            }
        }
    }
}
