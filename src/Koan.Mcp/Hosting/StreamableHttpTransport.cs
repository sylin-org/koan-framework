using System;
using System.Buffers;
using System.IO;
using System.Net;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Koan.Core;
using Koan.Mcp.Execution;
using Koan.Mcp.Infrastructure;
using Koan.Mcp.Options;
using Koan.Web.Authorization;
using Koan.Web.Controllers;
using Koan.Web.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace Koan.Mcp.Hosting;

/// <summary>
/// AI-0037, SEC-0039 — the MCP Streamable HTTP transport, with no session. A single endpoint at <c>{baseRoute}</c>:
/// <list type="bullet">
/// <item><b>POST</b> — one client→server JSON-RPC message, standing alone: a notification is acked <c>202</c> with no body,
/// a request is answered as one <c>application/json</c> object. A <c>Mcp-Session-Id</c> a client still sends means nothing.</item>
/// <item><b>GET</b> — a browser is handed to the <see cref="IMcpConsoleRenderer"/> when one is registered; anything else is
/// <c>405</c>, the specification's answer from an endpoint that offers no stream.</item>
/// </list>
/// Every request dispatches through the shared <see cref="McpRpcDispatcher"/> as the principal its own credential and
/// connection name (SEC-0016). A tool call is already a fresh request, so nothing is kept between requests.
/// </summary>
public sealed class StreamableHttpTransport
{
    private const string ProtocolVersionHeader = "MCP-Protocol-Version";

    private readonly McpServer _server;
    private readonly McpRpcDispatcher _dispatcher;
    private readonly IOptionsMonitor<McpServerOptions> _options;
    private readonly ILogger<StreamableHttpTransport> _logger;
    private readonly SemaphoreSlim? _gate;

    public StreamableHttpTransport(
        McpServer server,
        McpRpcDispatcher dispatcher,
        IOptionsMonitor<McpServerOptions> options,
        ILogger<StreamableHttpTransport> logger)
    {
        _server = server ?? throw new ArgumentNullException(nameof(server));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        // The limiter is sized once, when the singleton transport is built; the timeout is read per call.
        var concurrent = options.CurrentValue.MaxConcurrentCalls;
        _gate = concurrent > 0 ? new SemaphoreSlim(concurrent, concurrent) : null;
    }

    /// <summary>
    /// SEC-0016, SEC-0039: the principal one HTTP request is authorized as: whoever the application's authentication found
    /// on it, or nobody, stamped with the origin tier of its own connection. SEC-0004 origin: a
    /// remote (HTTP) caller is never <c>local</c>; it is <c>internal</c> only from a declared trusted network.
    /// </summary>
    public static ClaimsPrincipal RequestPrincipal(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var originOptions = context.RequestServices.GetService<IOptions<OriginOptions>>()?.Value ?? OriginOptions.Empty;
        return OriginStamp.Apply(context.User ?? new ClaimsPrincipal(), OriginResolver.FromHttpContext(context, originOptions));
    }

    // ---- POST {baseRoute} : a single client→server JSON-RPC message ------------------------------------------------

    public async Task HandlePost(HttpContext context)
    {
        if (context is null) throw new ArgumentNullException(nameof(context));
        var options = _options.CurrentValue;
        if (!await Preflight(context, options)) return;

        // The spec requires a POST client to accept BOTH representations the server may choose between.
        if (!AcceptsJsonAndEventStream(context.Request))
        {
            await Refuse(context, StatusCodes.Status406NotAcceptable, ServerError,
                "Accept must include both application/json and text/event-stream.");
            return;
        }

        // SEC-0039: a JSON-RPC message is JSON. A page of another site cannot send this content type without a preflight
        // no CORS policy grants, so a form or a text/plain post never reaches a tool.
        if (!context.Request.HasJsonContentType())
        {
            await Refuse(context, StatusCodes.Status415UnsupportedMediaType, ServerError,
                "A JSON-RPC message is sent as application/json.");
            return;
        }

        // 2025-06-18 removed batching: the body is a single JSON-RPC message.
        var (parsed, payload, tooLarge) = await ReadJsonBody(context, options);
        if (tooLarge)
        {
            await Refuse(context, StatusCodes.Status413PayloadTooLarge, ServerError,
                $"A JSON-RPC message is at most {options.MaxRequestBodyBytes} bytes ({ConfigurationConstants.FullKey(ConfigurationConstants.Keys.MaxRequestBodyBytes)}).");
            return;
        }
        if (!parsed)
        {
            await Refuse(context, StatusCodes.Status400BadRequest, ParseError, "The body is not valid JSON.");
            return;
        }
        if (!JsonRpcEnvelope.TryParse(payload, out var envelope, out var parseError))
        {
            await Refuse(context, StatusCodes.Status400BadRequest, InvalidRequest, parseError ?? "This is not a JSON-RPC request.");
            return;
        }

        // initialize is exempt from the protocol-version header: it is where the version is negotiated, in the JSON body.
        if (!string.Equals(envelope.Method, "initialize", StringComparison.Ordinal) && !ValidateProtocolVersion(context, out var protocolError))
        {
            await Refuse(context, StatusCodes.Status400BadRequest, ServerError, protocolError);
            return;
        }

        // A JSON-RPC notification (no id) yields no response → ack with 202 and no body (spec).
        if (envelope.Id is null)
        {
            context.Response.StatusCode = StatusCodes.Status202Accepted;
            return;
        }

        // Dispatch is bounded by wall clock and, when configured, by how many run at once.
        if (_gate is not null && !await _gate.WaitAsync(0, context.RequestAborted))
        {
            context.Response.Headers.RetryAfter = "1";
            await Refuse(context, StatusCodes.Status429TooManyRequests, ServerError,
                $"At most {options.MaxConcurrentCalls} calls run at once ({ConfigurationConstants.FullKey(ConfigurationConstants.Keys.MaxConcurrentCalls)}).");
            return;
        }

        JsonObject? response;
        try
        {
            using var bound = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
            if (options.CallTimeoutSeconds > 0) bound.CancelAfter(TimeSpan.FromSeconds(options.CallTimeoutSeconds));
            try
            {
                response = await _dispatcher.Dispatch(envelope, RequestPrincipal(context), _server.CreateHandler(), bound.Token);
            }
            catch (OperationCanceledException) when (!context.RequestAborted.IsCancellationRequested)
            {
                await Refuse(context, StatusCodes.Status504GatewayTimeout, ServerError,
                    $"The call ran past {options.CallTimeoutSeconds} seconds ({ConfigurationConstants.FullKey(ConfigurationConstants.Keys.CallTimeoutSeconds)}).");
                return;
            }
        }
        finally
        {
            _gate?.Release();
        }
        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsync(response is null ? string.Empty : McpJson.ToCompactJson(response), context.RequestAborted);
    }

    // ---- GET {baseRoute} : the console (browser), and otherwise no stream ------------------------------------------

    /// <summary>
    /// The core owns the bare <c>GET {baseRoute}</c> (AI-0037 D-C). A browser (<c>text/html</c> / <c>?format=html</c>) is
    /// delegated to the registered <see cref="IMcpConsoleRenderer"/> (anonymous — the WEB-0072 discoverable human face).
    /// Anything else is told there is no stream to open.
    /// </summary>
    public async Task HandleGet(HttpContext context)
    {
        if (context is null) throw new ArgumentNullException(nameof(context));
        var options = _options.CurrentValue;

        if (!OriginAllowed(context, options))
        {
            await Refuse(context, StatusCodes.Status403Forbidden, ServerError,
                "The request's Host or Origin is not this application's.");
            return;
        }

        var format = context.Request.Query["format"].ToString();
        var wantsConsole = string.Equals(format, "html", StringComparison.OrdinalIgnoreCase)
            || (!string.Equals(format, "json", StringComparison.OrdinalIgnoreCase) && AcceptsHtml(context.Request));
        if (wantsConsole && context.RequestServices.GetService<IMcpConsoleRenderer>() is { } renderer)
        {
            await renderer.RenderConsole(context, ResolveBaseRoute(options));
            return;
        }

        if (!options.EnableStreamableHttpTransport)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        context.Response.Headers.Allow = "POST";
        await Refuse(context, StatusCodes.Status405MethodNotAllowed, ServerError, "This server keeps no session and pushes nothing: POST each request on its own.");
    }

    // ---- shared plumbing -------------------------------------------------------------------------------------------

    /// <summary>Enabled + HTTPS-in-prod + Origin (DNS-rebinding) checks. Writes the failure response and returns false
    /// when a check fails.</summary>
    private async Task<bool> Preflight(HttpContext context, McpServerOptions options)
    {
        if (!options.EnableStreamableHttpTransport)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return false;
        }

        var posture = context.RequestServices?.GetService<KoanEnvironment>()?.Snapshot ?? KoanEnv.CurrentSnapshot;
        if (posture.IsProduction && !posture.InContainer && !context.Request.IsHttps)
        {
            await Refuse(context, StatusCodes.Status400BadRequest, ServerError,
                "Streamable HTTP transport requires HTTPS in non-containerized production environments.");
            return false;
        }

        if (!OriginAllowed(context, options))
        {
            await Refuse(context, StatusCodes.Status403Forbidden, ServerError,
                "The request's Host or Origin is not this application's.");
            return false;
        }

        return true;
    }

    /// <summary>
    /// AI-0042 — the DNS-rebinding guard the specification asks for, in two parts that neither lets the request vouch for itself.
    /// The <c>Host</c> must be one the application is known by: its base URL's host (<see cref="KoanWebBaseUrl.Current"/>) or a
    /// loopback name. A browser that a rebound name has pointed here sends that name as both <c>Host</c> and <c>Origin</c>, so
    /// equality of the two proves nothing. Where nothing names the application, <see cref="KoanWebBaseUrl.DerivesFromRequests"/> is the
    /// one decision (ARCH-0128): Production refuses a host it was not told, every lower environment says so once and goes on.
    /// A browser also always sends <c>Origin</c> on a post, which must be the base URL's, or one <c>Koan:Mcp:AllowedOrigins</c> names.
    /// A request with no <c>Origin</c> is not a browser's cross-site post, and passes the second part.
    /// </summary>
    public static bool OriginAllowed(HttpContext context, McpServerOptions options)
    {
        var baseUrl = context.RequestServices.GetService<KoanWebBaseUrl>();
        var named = baseUrl?.Current;
        if (!HostAllowed(context, options, baseUrl, named)) return false;

        var origin = context.Request.Headers.Origin.ToString();
        if (string.IsNullOrEmpty(origin)) return true;
        if (options.AllowedOrigins.Length > 0
            && options.AllowedOrigins.Any(o => string.Equals(o.TrimEnd('/'), origin, StringComparison.OrdinalIgnoreCase)))
            return true;
        if (options.AllowedOrigins.Length > 0 && named is null) return false;

        // Reaching here with nothing named means the host check let the request's own address stand for the application's.
        var own = named ?? KoanWebBaseUrlOrigin(context, baseUrl);
        return own is not null && Uri.TryCreate(own, UriKind.Absolute, out var application) && Uri.TryCreate(origin, UriKind.Absolute, out var sent)
               && string.Equals(application.GetLeftPart(UriPartial.Authority), sent.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase);
    }

    private static string? KoanWebBaseUrlOrigin(HttpContext context, KoanWebBaseUrl? baseUrl)
        => baseUrl is null ? $"{context.Request.Scheme}://{context.Request.Host}" : baseUrl.DerivesFromRequests ? baseUrl.Resolve(context.Request) : null;

    private static bool HostAllowed(HttpContext context, McpServerOptions options, KoanWebBaseUrl? baseUrl, string? named)
    {
        var host = context.Request.Host;
        if (!host.HasValue || IsLoopbackHost(host.Host)) return true;
        // An origin the application declared it serves is also a host it is known by.
        if (options.AllowedOrigins.Any(o => Uri.TryCreate(o.Trim(), UriKind.Absolute, out var declared)
                                            && string.Equals(declared.Host, host.Host, StringComparison.OrdinalIgnoreCase)))
            return true;
        if (named is not null)
            return Uri.TryCreate(named, UriKind.Absolute, out var application)
                   && string.Equals(application.Host, host.Host, StringComparison.OrdinalIgnoreCase);
        // Nothing names the application: derive from the request only where the environment lets Koan (and say so once).
        if (baseUrl is null) return true;
        if (!baseUrl.DerivesFromRequests) return false;
        baseUrl.Resolve(context.Request);
        return true;
    }

    private static bool IsLoopbackHost(string host)
        => string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
           || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
           || (IPAddress.TryParse(host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address));

    private static bool ValidateProtocolVersion(HttpContext context, out string error)
    {
        error = string.Empty;
        var header = context.Request.Headers[ProtocolVersionHeader].ToString();
        if (string.IsNullOrEmpty(header)) return true; // absent → assume 2025-03-26 (spec back-compat)
        if (McpRpcHandler.SupportedProtocolVersions.Contains(header)) return true;
        error = $"Unsupported MCP-Protocol-Version '{header}'.";
        return false;
    }

    private static bool AcceptsJsonAndEventStream(HttpRequest request)
    {
        var accept = request.Headers.Accept;
        if (accept.Count == 0) return false; // the spec requires the client to advertise both
        return AcceptIncludes(accept, "application/json") && AcceptIncludes(accept, "text/event-stream");
    }

    /// <summary>The console (HTML) negotiation, ported verbatim from the Explorer: <c>text/html</c> present AND both
    /// <c>text/event-stream</c> and <c>application/json</c> absent — i.e. a browser, never an MCP client.</summary>
    private static bool AcceptsHtml(HttpRequest request)
    {
        var accept = request.Headers.Accept.ToString();
        if (string.IsNullOrEmpty(accept)) return false;
        var tokens = accept
            .Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Split(';')[0].Trim().ToLowerInvariant())
            .ToHashSet();
        return tokens.Contains("text/html")
            && !tokens.Contains("text/event-stream")
            && !tokens.Contains("application/json");
    }

    private static string ResolveBaseRoute(McpServerOptions options)
    {
        var route = string.IsNullOrWhiteSpace(options.HttpRoute) ? "/mcp" : options.HttpRoute.TrimEnd('/');
        return string.IsNullOrEmpty(route) ? "/mcp" : route;
    }

    private static bool AcceptIncludes(StringValues accept, string mediaType)
    {
        var slash = mediaType.IndexOf('/');
        var typeWildcard = slash > 0 ? string.Concat(mediaType.AsSpan(0, slash), "/*") : null;
        foreach (var raw in accept)
        {
            if (string.IsNullOrEmpty(raw)) continue;
            foreach (var part in raw.Split(','))
            {
                var token = part.Split(';')[0].Trim();
                if (token.Length == 0) continue;
                if (token == "*/*") return true;
                if (string.Equals(token, mediaType, StringComparison.OrdinalIgnoreCase)) return true;
                if (typeWildcard is not null && string.Equals(token, typeWildcard, StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Reads the body once, into one buffer that never grows past <see cref="McpServerOptions.MaxRequestBodyBytes"/>, and parses that
    /// buffer once into a <see cref="JsonNode"/>. A declared length over the cap is refused before a byte is read.
    /// </summary>
    private async Task<(bool Parsed, JsonNode? Node, bool TooLarge)> ReadJsonBody(HttpContext context, McpServerOptions options)
    {
        var cap = options.MaxRequestBodyBytes;
        if (cap > 0 && context.Request.ContentLength > cap) return (false, null, true);
        try
        {
            var buffer = new ArrayBufferWriter<byte>();
            var body = context.Request.Body;
            while (true)
            {
                var memory = buffer.GetMemory(8192);
                var read = await body.ReadAsync(memory, context.RequestAborted);
                if (read == 0) break;
                buffer.Advance(read);
                if (cap > 0 && buffer.WrittenCount > cap) return (false, null, true);
            }
            return (true, JsonNode.Parse(buffer.WrittenSpan), false);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Invalid JSON submitted to the MCP Streamable HTTP endpoint.");
            return (false, null, false);
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "I/O failure reading the MCP Streamable HTTP POST body.");
            return (false, null, false);
        }
    }

    /// <summary>JSON-RPC's code for a body that is not JSON.</summary>
    private const int ParseError = -32700;

    /// <summary>JSON-RPC's code for a message that is not a request.</summary>
    private const int InvalidRequest = -32600;

    /// <summary>JSON-RPC's first code for a server's own refusal, which the transport's are.</summary>
    private const int ServerError = -32000;

    /// <summary>A refusal of the transport (AI-0042): its HTTP status, and a JSON-RPC error with no id, as the specification has a
    /// server answer what it cannot accept, whose <c>data</c> is the <see cref="Problem"/> every failure at the edge carries.</summary>
    private static Task Refuse(HttpContext context, int status, int code, string message)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json";
        var error = McpRpcDispatcher.CreateError(null, code, message, Koan.Mcp.CustomTools.ToolAnswers.Json(new Problem(status, message)));
        return context.Response.WriteAsync(McpJson.ToCompactJson(error), context.RequestAborted);
    }
}
