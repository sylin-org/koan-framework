using System.Text.Json;

namespace Koan.AI.Connectors.Testing;

/// <summary>
/// One request the <see cref="AiWireServer"/> received, exactly as it crossed the socket, plus the status the server
/// answered. Specs assert on these records — method, path, query, headers, and JSON fields — never on their own stub.
/// </summary>
public sealed class AiWireExchange
{
    private readonly Lazy<JsonElement?> _json;

    internal AiWireExchange(
        int sequence,
        string method,
        string path,
        string query,
        IReadOnlyDictionary<string, string> headers,
        string body)
    {
        Sequence = sequence;
        Method = method;
        Path = path;
        Query = query;
        Headers = headers;
        Body = body;
        _json = new Lazy<JsonElement?>(ParseBody, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>The 1-based arrival order of this request on its server.</summary>
    public int Sequence { get; }

    /// <summary>The HTTP method, upper case (for example <c>POST</c>).</summary>
    public string Method { get; }

    /// <summary>The request path without query (for example <c>/v1/chat/completions</c>).</summary>
    public string Path { get; }

    /// <summary>The raw query string including its leading <c>?</c>, or empty (for example <c>?alt=sse</c>).</summary>
    public string Query { get; }

    /// <summary>Every request header, case-insensitive by name; repeated headers are joined with <c>", "</c>.</summary>
    public IReadOnlyDictionary<string, string> Headers { get; }

    /// <summary>The request body decoded as UTF-8; empty when there was none.</summary>
    public string Body { get; }

    /// <summary>The status the server answered: the scripted status, <see cref="AiWireServer.UnmatchedStatus"/> for an
    /// unmatched request, or 0 while the answer is still being written or when the connection was aborted.</summary>
    public int Status { get; internal set; }

    /// <summary>Whether no scripted responder matched this request.</summary>
    public bool Unmatched { get; internal set; }

    /// <summary>The body parsed as JSON (a detached clone), or null when the body is empty or not JSON.</summary>
    public JsonElement? Json => _json.Value;

    /// <summary>The body parsed as JSON; throws when it is not JSON, so a spec fails at the right line.</summary>
    public JsonElement RequireJson()
        => Json ?? throw new InvalidOperationException($"Request #{Sequence} {Method} {Path} did not carry a JSON body: '{Body}'.");

    /// <summary>A header value by case-insensitive name, or null when absent.</summary>
    public string? Header(string name) => Headers.TryGetValue(name, out var value) ? value : null;

    /// <inheritdoc />
    public override string ToString() => $"#{Sequence} {Method} {Path}{Query} -> {Status}";

    private JsonElement? ParseBody()
    {
        if (string.IsNullOrWhiteSpace(Body))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(Body);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
