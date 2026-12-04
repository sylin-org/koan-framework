using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;
using Koan.AI.Resilience;
using Koan.AI.Streaming;
using Koan.Core.Http;
using Koan.Core.Nodes;
using Koan.Core.Routes;
using Koan.Core.Security;
using Microsoft.Extensions.Configuration;

namespace Koan.AI.Adapters.OpenAiWire;

/// <summary>
/// A local server that speaks the whole OpenAI wire (LM Studio, llama.cpp): it chats, streams, takes tools, constrains
/// an answer to a schema, embeds and lists its models, and it is probed where it is placed. A provider is this type
/// with its <see cref="OpenAiWireDialect"/> row.
/// </summary>
public sealed class OpenAiWireAdapter : OpenAiWireAdapterBase, INativeSchema, IEmbed, IAiModelCatalog, IAdapterProbe, IDisposable
{
    private AdapterHttp? _probe;
    private int _disposed;

    /// <summary>The wire for <paramref name="dialect"/>, declared to the AI layer as <paramref name="profile"/>.</summary>
    public OpenAiWireAdapter(OpenAiWireDialect dialect, AiProfile profile, AdapterGraph graph)
        : base(dialect, profile, graph)
    {
    }

    /// <inheritdoc />
    public Task<AiEmbeddingsResponse> Embed(AiEmbeddingsRequest request, CancellationToken ct = default)
        => EmbedOnWire(request, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
        => ListModelsOnWire(ct);

    /// <summary>
    /// The profile of a local OpenAI-compatible server (LM Studio, llama.cpp): its servers from
    /// <c>{section}:Endpoints</c>, else <c>ConnectionStrings:{name}</c> (a Zen Garden intent included, which compose
    /// resolves), else <c>auto</c> to discover one; both placements is the node's Misconfigured verdict. The key is
    /// optional; the default model serves chat and embed.
    /// </summary>
    public static AiProfile Local(
        OpenAiWireDialect dialect, OpenAiCompatibleOptions options, IConfiguration? configuration, AiRetryOptions retry)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(retry);
        var model = string.IsNullOrWhiteSpace(options.DefaultModel) ? null : options.DefaultModel.Trim();
        return new AiProfile
        {
            Transport = AiTransport.Local,
            Priority = options.Priority,
            Routes = LocalRoutes(dialect, options, configuration, out var misconfigured),
            RouteSetting = $"{dialect.Section}:Endpoints",
            Misconfigured = misconfigured,
            Usage = UsageShape.Cumulative,
            Node = new AdapterProfile
            {
                Timeout = options.ReadyTimeout,
                Credential = CredentialResolver.Optional.FromOptions($"{dialect.Section}:ApiKey", options.ApiKey),
                Http = Http(dialect, retry, TimeSpan.FromSeconds(options.RequestTimeoutSeconds))
            },
            DefaultLimits = dialect.DefaultLimits,
            DefaultModels = model is null
                ? new Dictionary<AiVerb, string>()
                : new Dictionary<AiVerb, string> { [AiVerb.Chat] = model, [AiVerb.Embed] = model }
        };
    }

    /// <summary>Asks the server at <paramref name="route"/>, once, with no key: <see cref="Ask"/>, the probe discovery
    /// uses too.</summary>
    public ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
        => Ask(ProbeClient(Base(Dialect, route)), route, Dialect, ct);

    /// <summary>
    /// The one probe of a server on this wire (R19): a GET of the dialect's probe route, else its model route, at
    /// <paramref name="route"/> through <paramref name="probe"/> (no retry, no key), bounded by <paramref name="ct"/>. A
    /// refusal answers Unauthenticated: the server is there. The node's reach and the connector's discovery both call it.
    /// </summary>
    public static async ValueTask<ProbeResult> Ask(
        AdapterHttp probe, string route, OpenAiWireDialect dialect, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(dialect);
        try
        {
            var path = dialect.ProbePath ?? dialect.ModelsPath ?? dialect.ChatPath;
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            using var response = await probe.At(Base(dialect, route)).Send(request, RetryScope.Never, ct: ct).ConfigureAwait(false);
            return ProbeResult.Reached($"{dialect.ProductLabel} answered /{path}.");
        }
        catch (Exception error)
        {
            return ProbeResult.From(error, $"Start {dialect.ProductLabel} at {route}, or configure the endpoint it listens on.");
        }
    }

    // The probe's client: no retry, no key, one connection pool for every route it is asked about.
    private AdapterHttp ProbeClient(Uri route)
    {
        var http = Volatile.Read(ref _probe);
        if (http is null)
        {
            var created = AdapterHttp.Create(new HttpProfile { Timeout = Ai.Node.Timeout }, route, credential: null, Graph.Time);
            http = Interlocked.CompareExchange(ref _probe, created, null) ?? created;
            if (!ReferenceEquals(http, created)) created.Dispose();
        }

        return http.At(route);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Interlocked.Exchange(ref _probe, null)?.Dispose();
    }

    private static IReadOnlyList<string> LocalRoutes(
        OpenAiWireDialect dialect,
        OpenAiCompatibleOptions options,
        IConfiguration? configuration,
        out (string Message, string Correction)? misconfigured)
    {
        misconfigured = null;
        var name = dialect.ConnectionStringName ?? dialect.Id;
        var endpointsKey = $"{dialect.Section}:Endpoints";
        var connection = configuration?[$"ConnectionStrings:{name}"]?.Trim();
        var endpoints = options.Endpoints.Where(static endpoint => !string.IsNullOrWhiteSpace(endpoint))
            .Select(dialect.Route).ToArray();
        if (!string.IsNullOrWhiteSpace(connection) && endpoints.Length > 0)
        {
            misconfigured = ($"{dialect.ProductLabel} placement is configured twice: ConnectionStrings:{name} and " +
                             $"{endpointsKey} both name a server.",
                $"Use ConnectionStrings:{name} for the endpoint or {endpointsKey}, not both.");
            return [];
        }

        if (endpoints.Length > 0) return endpoints;
        return [string.IsNullOrWhiteSpace(connection) ? "auto" : dialect.Route(connection)];
    }
}
