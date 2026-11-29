using System.Text;
using Microsoft.AspNetCore.Http;

namespace Koan.AI.Connectors.Testing;

/// <summary>
/// One scripted answer of the <see cref="AiWireServer"/>: a body with a status and headers, a server-sent-event
/// stream written event by event with a flush after each, a bare status, or an aborted connection.
/// </summary>
public sealed class AiWireResponse
{
    private const string JsonContentType = "application/json";
    private const string EventStreamContentType = "text/event-stream";
    private const string EventTerminator = "\n\n";
    private const string CrlfEventTerminator = "\r\n\r\n";

    private readonly List<KeyValuePair<string, string>> _headers = [];

    private AiWireResponse(AiWireResponseKind kind, int status, string? contentType, string? body, IReadOnlyList<string>? events)
    {
        Kind = kind;
        StatusCode = status;
        ContentType = contentType;
        Body = body;
        Events = events;
    }

    /// <summary>What the server does with this answer.</summary>
    public AiWireResponseKind Kind { get; }

    /// <summary>The HTTP status written (ignored for <see cref="AiWireResponseKind.Abort"/>).</summary>
    public int StatusCode { get; }

    /// <summary>The <c>Content-Type</c> written, or null for none.</summary>
    public string? ContentType { get; }

    /// <summary>The body written for <see cref="AiWireResponseKind.Body"/>.</summary>
    public string? Body { get; }

    /// <summary>The raw events written for <see cref="AiWireResponseKind.EventStream"/>, each followed by a flush.</summary>
    public IReadOnlyList<string>? Events { get; }

    /// <summary>The extra response headers, in order (for example <c>Retry-After</c>).</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Headers => _headers;

    /// <summary>Answers <paramref name="json"/> as <c>application/json</c> with <paramref name="status"/>.</summary>
    public static AiWireResponse Json(int status, string json)
        => new(AiWireResponseKind.Body, status, JsonContentType, json ?? string.Empty, null);

    /// <summary>Answers <paramref name="json"/> as <c>200 application/json</c>.</summary>
    public static AiWireResponse Json(string json) => Json(StatusCodes.Status200OK, json);

    /// <summary>Answers an arbitrary body with an explicit content type (for example a recorded upstream answer).</summary>
    public static AiWireResponse Text(int status, string body, string? contentType)
        => new(AiWireResponseKind.Body, status, contentType, body ?? string.Empty, null);

    /// <summary>Answers a bare status with an empty body.</summary>
    public static AiWireResponse Status(int status)
        => new(AiWireResponseKind.Body, status, null, string.Empty, null);

    /// <summary>
    /// Answers <c>200 text/event-stream</c> and writes each raw event in order, flushing after each one. An event that
    /// does not already end with a blank line (<c>"\n\n"</c>) gets one appended, so every event is framed. Build
    /// events with <see cref="AiWireSse"/>.
    /// </summary>
    public static AiWireResponse Sse(IEnumerable<string> events)
        => Sse(StatusCodes.Status200OK, events);

    /// <summary>Answers an event stream with an explicit status (see <see cref="Sse(IEnumerable{string})"/>).</summary>
    public static AiWireResponse Sse(int status, IEnumerable<string> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        var framed = events
            .Select(static raw => raw.EndsWith(EventTerminator, StringComparison.Ordinal) ||
                                  raw.EndsWith(CrlfEventTerminator, StringComparison.Ordinal)
                ? raw
                : raw + EventTerminator)
            .ToArray();
        return new AiWireResponse(AiWireResponseKind.EventStream, status, EventStreamContentType, null, framed);
    }

    /// <summary>Aborts the connection without an answer, so the client sees a transport failure.</summary>
    public static AiWireResponse Abort()
        => new(AiWireResponseKind.Abort, 0, null, null, null);

    /// <summary>Adds a response header (for example <c>WithHeader("Retry-After", "2")</c>) and returns this answer.</summary>
    public AiWireResponse WithHeader(string name, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _headers.Add(new KeyValuePair<string, string>(name, value ?? string.Empty));
        return this;
    }

    internal async Task Write(HttpContext context)
    {
        if (Kind == AiWireResponseKind.Abort)
        {
            context.Abort();
            return;
        }

        var response = context.Response;
        response.StatusCode = StatusCode;
        if (ContentType is not null)
        {
            response.ContentType = ContentType;
        }

        foreach (var (name, value) in _headers)
        {
            response.Headers.Append(name, value);
        }

        var aborted = context.RequestAborted;
        if (Kind == AiWireResponseKind.EventStream)
        {
            response.Headers.CacheControl = "no-cache";
            await response.StartAsync(aborted).ConfigureAwait(false);
            foreach (var raw in Events ?? [])
            {
                await response.Body.WriteAsync(Encoding.UTF8.GetBytes(raw), aborted).ConfigureAwait(false);
                await response.Body.FlushAsync(aborted).ConfigureAwait(false);
            }

            return;
        }

        if (!string.IsNullOrEmpty(Body))
        {
            await response.WriteAsync(Body, Encoding.UTF8, aborted).ConfigureAwait(false);
        }
    }
}
