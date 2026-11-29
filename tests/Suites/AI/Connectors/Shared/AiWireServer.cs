using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Koan.AI.Connectors.Testing;

/// <summary>
/// A real Kestrel server on a free loopback port that speaks whatever wire a spec scripts: real sockets, real headers,
/// real <c>text/event-stream</c> framing with a flush per event. Every request is journaled in arrival order as an
/// <see cref="AiWireExchange"/>; a request no script matches is answered <see cref="UnmatchedStatus"/> and journaled
/// with <see cref="AiWireExchange.Unmatched"/> set, so a spec can prove nothing unexpected was called.
/// </summary>
/// <remarks>
/// Matching order for each request: the first queued answer whose route matches
/// (<see cref="Enqueue(string, string, AiWireResponse)"/>), else the first unscoped queued answer
/// (<see cref="Enqueue(AiWireResponse)"/>), each consumed once; else the first persistent handler whose predicate
/// matches (<see cref="Handle(Func{AiWireExchange, bool}, Func{AiWireExchange, AiWireResponse})"/>), in registration order.
/// </remarks>
public sealed class AiWireServer : IAsyncDisposable
{
    /// <summary>The status answered to a request no script matched.</summary>
    public const int UnmatchedStatus = 599;

    private const string LoopbackBinding = "http://127.0.0.1:0";

    private readonly object _gate = new();
    private readonly List<AiWireExchange> _journal = [];
    private readonly List<QueuedAnswer> _queue = [];
    private readonly List<Handler> _handlers = [];
    private WebApplication? _app;
    private int _sequence;

    private AiWireServer()
    {
    }

    /// <summary>The server's base URL without a trailing slash, for example <c>http://127.0.0.1:53124</c>.</summary>
    public string BaseUrl { get; private set; } = string.Empty;

    /// <summary><see cref="BaseUrl"/> as an absolute <see cref="Uri"/>.</summary>
    public Uri BaseUri => new(BaseUrl, UriKind.Absolute);

    /// <summary>A snapshot of every request received so far, in arrival order.</summary>
    public IReadOnlyList<AiWireExchange> Exchanges
    {
        get
        {
            lock (_gate)
            {
                return _journal.ToArray();
            }
        }
    }

    /// <summary>A snapshot of the requests no script matched.</summary>
    public IReadOnlyList<AiWireExchange> UnmatchedExchanges => Exchanges.Where(static exchange => exchange.Unmatched).ToArray();

    /// <summary>Starts a server bound to <c>127.0.0.1</c> on a port the OS assigns.</summary>
    public static async Task<AiWireServer> Start(CancellationToken cancellationToken = default)
    {
        var server = new AiWireServer();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [] });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls(LoopbackBinding);
        var app = builder.Build();
        app.Run(server.Serve);

        await app.StartAsync(cancellationToken).ConfigureAwait(false);
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses.FirstOrDefault()
            ?? throw new InvalidOperationException("Kestrel did not report a bound address.");

        server._app = app;
        server.BaseUrl = address.TrimEnd('/');
        return server;
    }

    /// <summary>Queues a one-time answer for the next request of any route.</summary>
    public AiWireServer Enqueue(AiWireResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        lock (_gate)
        {
            _queue.Add(new QueuedAnswer(null, null, response));
        }

        return this;
    }

    /// <summary>Queues a one-time answer for the next request whose method and path match (case-insensitive; the
    /// path excludes the query).</summary>
    public AiWireServer Enqueue(string method, string path, AiWireResponse response)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(response);
        lock (_gate)
        {
            _queue.Add(new QueuedAnswer(method, path, response));
        }

        return this;
    }

    /// <summary>Registers a persistent handler: every request matching <paramref name="predicate"/> that no queued
    /// answer claimed is answered by <paramref name="responder"/>.</summary>
    public AiWireServer Handle(Func<AiWireExchange, bool> predicate, Func<AiWireExchange, AiWireResponse> responder)
    {
        ArgumentNullException.ThrowIfNull(responder);
        return Handle(predicate, (exchange, _) => Task.FromResult(responder(exchange)));
    }

    /// <summary>Registers a persistent asynchronous handler (for example <see cref="AiWireRecordingProxy.Forward"/>).</summary>
    public AiWireServer Handle(
        Func<AiWireExchange, bool> predicate,
        Func<AiWireExchange, CancellationToken, Task<AiWireResponse>> responder)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        ArgumentNullException.ThrowIfNull(responder);
        lock (_gate)
        {
            _handlers.Add(new Handler(predicate, responder));
        }

        return this;
    }

    /// <summary>Clears the journal, the queued answers, and the handlers, so one server can serve many specs.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _journal.Clear();
            _queue.Clear();
            _handlers.Clear();
            _sequence = 0;
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        var app = Interlocked.Exchange(ref _app, null);
        if (app is null)
        {
            return;
        }

        try
        {
            await app.StopAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }

        await app.DisposeAsync().ConfigureAwait(false);
    }

    private async Task Serve(HttpContext context)
    {
        var request = context.Request;
        string body;
        using (var reader = new StreamReader(request.Body, Encoding.UTF8))
        {
            body = await reader.ReadToEndAsync(context.RequestAborted).ConfigureAwait(false);
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in request.Headers)
        {
            headers[header.Key] = string.Join(", ", header.Value.ToArray());
        }

        AiWireExchange exchange;
        Func<AiWireExchange, CancellationToken, Task<AiWireResponse>>? responder = null;
        AiWireResponse? queued = null;
        lock (_gate)
        {
            exchange = new AiWireExchange(
                ++_sequence,
                request.Method.ToUpperInvariant(),
                request.Path.Value ?? "/",
                request.QueryString.Value ?? string.Empty,
                headers,
                body);
            _journal.Add(exchange);

            var index = _queue.FindIndex(answer => answer.Matches(exchange) && answer.Method is not null);
            if (index < 0)
            {
                index = _queue.FindIndex(static answer => answer.Method is null);
            }

            if (index >= 0)
            {
                queued = _queue[index].Response;
                _queue.RemoveAt(index);
            }
            else
            {
                responder = _handlers.FirstOrDefault(handler => handler.Predicate(exchange))?.Responder;
            }
        }

        var answer = queued ?? (responder is null ? null : await responder(exchange, context.RequestAborted).ConfigureAwait(false));
        if (answer is null)
        {
            exchange.Unmatched = true;
            exchange.Status = UnmatchedStatus;
            await AiWireResponse.Text(
                    UnmatchedStatus,
                    $"{{\"error\":{{\"message\":\"AiWireServer has no script for {exchange.Method} {exchange.Path}\"}}}}",
                    "application/json")
                .Write(context)
                .ConfigureAwait(false);
            return;
        }

        exchange.Status = answer.Kind == AiWireResponseKind.Abort ? 0 : answer.StatusCode;
        await answer.Write(context).ConfigureAwait(false);
    }

    private sealed record QueuedAnswer(string? Method, string? Path, AiWireResponse Response)
    {
        public bool Matches(AiWireExchange exchange)
            => Method is not null &&
               string.Equals(Method, exchange.Method, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(Path, exchange.Path, StringComparison.OrdinalIgnoreCase);
    }

    private sealed record Handler(
        Func<AiWireExchange, bool> Predicate,
        Func<AiWireExchange, CancellationToken, Task<AiWireResponse>> Responder);
}
