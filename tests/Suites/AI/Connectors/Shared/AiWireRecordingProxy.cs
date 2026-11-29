using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Koan.AI.Connectors.Testing;

/// <summary>
/// Forwards every request an <see cref="AiWireServer"/> receives to a real upstream base URL and writes one sanitized
/// JSON fixture per exchange to a directory (live cells only, when <see cref="AiLive.RecordDirectory"/> is set). The
/// adapter under test points at the wire server; the wire server forwards credentials upstream untouched, and only the
/// written fixture is scrubbed by <see cref="AiWireSanitizer"/>: credential, identity, and cookie headers are removed,
/// and IP addresses, key-shaped tokens, and credential query parameters are replaced in every remaining value and body.
/// </summary>
/// <remarks>
/// Responses are buffered before they are replayed to the adapter, so an SSE answer keeps its exact framing but not its
/// upstream timing. Fixture file names are <c>{provider}-{sequence:000}-{method}-{path}.json</c>.
/// </remarks>
public sealed class AiWireRecordingProxy : IDisposable
{
    private static readonly TimeSpan UpstreamTimeout = TimeSpan.FromMinutes(2);

    private static readonly HashSet<string> HopByHopHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host",
        "Connection",
        "Keep-Alive",
        "Transfer-Encoding",
        "Content-Length",
        "Upgrade",
        "TE",
        "Trailer",
        "Proxy-Connection",
        "Accept-Encoding",
        "Content-Encoding"
    };

    private readonly Uri _upstream;
    private readonly string _directory;
    private readonly string _provider;
    private readonly HttpClient _http;
    private readonly List<string> _written = [];
    private readonly object _gate = new();

    /// <summary>Creates a proxy to <paramref name="upstream"/> that records into <paramref name="directory"/>.</summary>
    /// <param name="upstream">The real provider base URL (for example <c>https://api.openai.com</c>).</param>
    /// <param name="directory">Where fixtures are written; created when missing.</param>
    /// <param name="provider">The provider id used in fixture names and content (for example <c>openai</c>).</param>
    public AiWireRecordingProxy(Uri upstream, string directory, string provider)
    {
        ArgumentNullException.ThrowIfNull(upstream);
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);

        _upstream = upstream;
        _directory = directory;
        _provider = provider;
        _http = new HttpClient(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false })
        {
            Timeout = UpstreamTimeout
        };
    }

    /// <summary>The fixture files written so far, in order.</summary>
    public IReadOnlyList<string> WrittenFiles
    {
        get
        {
            lock (_gate)
            {
                return _written.ToArray();
            }
        }
    }

    /// <summary>Installs this proxy as a catch-all handler on <paramref name="server"/>.</summary>
    public AiWireRecordingProxy AttachTo(AiWireServer server)
    {
        ArgumentNullException.ThrowIfNull(server);
        server.Handle(static _ => true, Forward);
        return this;
    }

    /// <summary>Forwards <paramref name="exchange"/> upstream, writes its sanitized fixture, and returns the upstream
    /// answer for the wire server to replay.</summary>
    public async Task<AiWireResponse> Forward(AiWireExchange exchange, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(exchange);

        var baseUrl = _upstream.ToString().TrimEnd('/');
        using var request = new HttpRequestMessage(new HttpMethod(exchange.Method), baseUrl + exchange.Path + exchange.Query);
        string? contentType = null;
        foreach (var (name, value) in exchange.Headers)
        {
            if (HopByHopHeaders.Contains(name))
            {
                continue;
            }

            if (string.Equals(name, "Content-Type", StringComparison.OrdinalIgnoreCase))
            {
                contentType = value;
                continue;
            }

            request.Headers.TryAddWithoutValidation(name, value);
        }

        if (exchange.Body.Length > 0)
        {
            request.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(exchange.Body));
            if (contentType is not null)
            {
                request.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
            }
        }

        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var responseHeaders = response.Headers
            .Concat(response.Content.Headers)
            .Select(static header => new KeyValuePair<string, string>(header.Key, string.Join(", ", header.Value)))
            .ToArray();

        WriteFixture(exchange, (int)response.StatusCode, responseHeaders, body);

        var replay = AiWireResponse.Text((int)response.StatusCode, body, response.Content.Headers.ContentType?.ToString());
        foreach (var (name, value) in responseHeaders)
        {
            if (!HopByHopHeaders.Contains(name) &&
                !string.Equals(name, "Content-Type", StringComparison.OrdinalIgnoreCase))
            {
                replay.WithHeader(name, value);
            }
        }

        return replay;
    }

    /// <inheritdoc />
    public void Dispose() => _http.Dispose();

    private void WriteFixture(
        AiWireExchange exchange,
        int status,
        IReadOnlyList<KeyValuePair<string, string>> responseHeaders,
        string responseBody)
    {
        Directory.CreateDirectory(_directory);
        var safePath = new string(exchange.Path.Select(static ch => char.IsLetterOrDigit(ch) ? ch : '-').ToArray()).Trim('-');
        var fileName = string.Create(
            CultureInfo.InvariantCulture,
            $"{_provider}-{exchange.Sequence:000}-{exchange.Method.ToLowerInvariant()}-{safePath}.json");
        var path = Path.Combine(_directory, fileName);

        using (var stream = File.Create(path))
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("provider", _provider);
            writer.WriteString("upstream", AiWireSanitizer.SanitizeText(_upstream.GetLeftPart(UriPartial.Authority)));
            writer.WriteStartObject("request");
            writer.WriteString("method", exchange.Method);
            writer.WriteString("path", AiWireSanitizer.SanitizeText(exchange.Path));
            writer.WriteString("query", AiWireSanitizer.SanitizeQuery(exchange.Query));
            WriteHeaders(writer, AiWireSanitizer.SanitizeHeaders(exchange.Headers.Where(static h => !HopByHopHeaders.Contains(h.Key))));
            writer.WriteString("body", AiWireSanitizer.SanitizeText(exchange.Body));
            writer.WriteEndObject();
            writer.WriteStartObject("response");
            writer.WriteNumber("status", status);
            WriteHeaders(writer, AiWireSanitizer.SanitizeHeaders(responseHeaders));
            writer.WriteString("body", AiWireSanitizer.SanitizeText(responseBody));
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        lock (_gate)
        {
            _written.Add(path);
        }
    }

    private static void WriteHeaders(Utf8JsonWriter writer, IReadOnlyDictionary<string, string> headers)
    {
        writer.WriteStartObject("headers");
        foreach (var (name, value) in headers)
        {
            writer.WriteString(name, value);
        }

        writer.WriteEndObject();
    }
}
