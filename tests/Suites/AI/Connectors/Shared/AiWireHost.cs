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
/// <para>The host is hermetic: its configuration is the settings dictionary alone, with no appsettings, environment
/// variables or command line, so a developer's real key or <c>Koan__*</c> variable never reaches it. A key a connector
/// reads by its variable name (<c>["ANTHROPIC_API_KEY"] = ...</c>) is a setting like any other.
/// <c>Koan:Ai:AutoDiscoveryEnabled</c> defaults to <c>false</c> so no local engine joins the topology, and
/// <c>Koan:BackgroundServices:Enabled</c> defaults to <c>false</c> so no periodic worker runs beside the spec; a
/// setting in the dictionary wins.</para>
/// <para>The host belongs to the flow that built it. <see cref="Enter"/> selects it for the calling flow, which a spec
/// holding several hosts needs. Call <see cref="Enter"/> synchronously in the spec's own flow (an <c>AsyncLocal</c>
/// change made inside an awaited helper does not flow back to its caller) and dispose its result before disposing the
/// host. <see cref="DisposeAsync"/> stops and disposes the host.</para>
/// </remarks>
public sealed class AiWireHost : IAsyncDisposable
{
    /// <summary>The host environment used when the caller names none.</summary>
    public const string DefaultEnvironment = "Test";

    private const string AutoDiscoveryKey = "Koan:Ai:AutoDiscoveryEnabled";
    private const string WorkersKey = "Koan:BackgroundServices:Enabled";
    private const string Disabled = "false";

    private IHost? _host;

    private AiWireHost(IHost host) => _host = host;

    /// <summary>The started host's service provider.</summary>
    public IServiceProvider Services => (_host ?? throw new ObjectDisposedException(nameof(AiWireHost))).Services;

    /// <summary>Builds and starts an <c>AddKoan()</c> host in the <see cref="DefaultEnvironment"/> environment.</summary>
    public static Task<AiWireHost> Start(IReadOnlyDictionary<string, string?> settings, CancellationToken cancellationToken = default)
        => Start(settings, DefaultEnvironment, configureServices: null, cancellationToken);

    /// <summary>Builds and starts an <c>AddKoan()</c> host.</summary>
    /// <param name="settings">The host's whole configuration.</param>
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

        // DisableDefaults: no appsettings, environment variables or command line join the host's configuration.
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            DisableDefaults = true,
            Args = [],
            EnvironmentName = environmentName
        });
        builder.Logging.ClearProviders();

        var effective = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            [AutoDiscoveryKey] = Disabled,
            [WorkersKey] = Disabled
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
