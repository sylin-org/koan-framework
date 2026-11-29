using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Koan.AI.Web.Tests.Support;

/// <summary>Wire helpers: exact JSON request bodies, SSE framing as a standard reader parses it, and every response
/// header value, so specs assert what crossed the boundary rather than a deserialized convenience.</summary>
internal static class AiWebWire
{
    public const string ProblemMediaType = "application/problem+json";
    public const string EventStreamMediaType = "text/event-stream";

    /// <summary>An obviously fake, key-shaped credential. It must never appear in any response.</summary>
    public const string FakeKey = "sk-test-not-a-real-key-0123456789abcdef";

    public static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    public static HttpRequestMessage Post(string path, string json, string? accept = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = Json(json) };
        if (accept is not null)
        {
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
        }

        return request;
    }

    public static async Task<JsonElement> ReadJson(HttpResponseMessage response, CancellationToken ct)
    {
        var text = await response.Content.ReadAsStringAsync(ct);
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    /// <summary>Every header name and value of the response and its content, as <c>name: value</c> lines.</summary>
    public static IReadOnlyList<string> HeaderLines(HttpResponseMessage response)
        => response.Headers
            .Concat(response.Content.Headers)
            .SelectMany(header => header.Value.Select(value => $"{header.Key}: {value}"))
            .ToArray();

    /// <summary>The single raw value of <paramref name="name"/>, or null when the response does not carry it.</summary>
    public static string? Header(HttpResponseMessage response, string name)
        => response.Headers.TryGetValues(name, out var values) ? string.Join(", ", values) : null;

    /// <summary>Parses a complete event-stream body into frames; comment lines are skipped.</summary>
    public static IReadOnlyList<AiWebSseFrame> ParseFrames(string body)
    {
        var frames = new List<AiWebSseFrame>();
        string? eventName = null;
        var data = new List<string>();
        foreach (var line in body.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            if (line.Length == 0)
            {
                Flush();
                continue;
            }

            Accept(line, ref eventName, data);
        }

        Flush();
        return frames;

        void Flush()
        {
            if (eventName is not null || data.Count > 0)
            {
                frames.Add(new AiWebSseFrame(eventName, string.Join('\n', data)));
            }

            eventName = null;
            data.Clear();
        }
    }

    /// <summary>Reads the next complete frame from an open event stream, or null when the stream ended first.</summary>
    public static async Task<AiWebSseFrame?> ReadFrame(StreamReader reader, CancellationToken ct)
    {
        string? eventName = null;
        var data = new List<string>();
        while (true)
        {
            var line = await reader.ReadLineAsync(ct);
            if (line is null)
            {
                return eventName is null && data.Count == 0 ? null : new AiWebSseFrame(eventName, string.Join('\n', data));
            }

            if (line.Length == 0)
            {
                if (eventName is not null || data.Count > 0)
                {
                    return new AiWebSseFrame(eventName, string.Join('\n', data));
                }

                continue;
            }

            Accept(line, ref eventName, data);
        }
    }

    private static void Accept(string line, ref string? eventName, List<string> data)
    {
        if (line.StartsWith(':'))
        {
            return;
        }

        var colon = line.IndexOf(':');
        var field = colon < 0 ? line : line[..colon];
        var value = colon < 0 ? string.Empty : line[(colon + 1)..];
        if (value.StartsWith(' '))
        {
            value = value[1..];
        }

        if (field == "event")
        {
            eventName = value;
        }
        else if (field == "data")
        {
            data.Add(value);
        }
    }
}
