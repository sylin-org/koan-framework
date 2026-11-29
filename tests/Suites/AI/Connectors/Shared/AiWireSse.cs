namespace Koan.AI.Connectors.Testing;

/// <summary>
/// Builds raw, fully framed server-sent events in each vendor's dialect for <see cref="AiWireResponse.Sse(IEnumerable{string})"/>.
/// Every event ends with a blank line; payloads are passed through verbatim, so a spec controls every byte.
/// </summary>
public static class AiWireSse
{
    /// <summary>The OpenAI/GLM stream terminator payload.</summary>
    public const string DonePayload = "[DONE]";

    private const string Lf = "\n";
    private const string Crlf = "\r\n";

    /// <summary>One event: an optional <c>event:</c> line, then one <c>data:</c> line per line of
    /// <paramref name="data"/>, then a blank line, using LF line endings.</summary>
    public static string Event(string? eventName, string data) => Event(eventName, data, Lf);

    /// <summary>One event with an explicit line ending (<c>"\n"</c> or <c>"\r\n"</c>), to prove CRLF tolerance.</summary>
    public static string Event(string? eventName, string data, string lineEnding)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentException.ThrowIfNullOrEmpty(lineEnding);

        var builder = new System.Text.StringBuilder();
        if (!string.IsNullOrWhiteSpace(eventName))
        {
            builder.Append("event: ").Append(eventName).Append(lineEnding);
        }

        foreach (var line in data.Replace(Crlf, Lf, StringComparison.Ordinal).Split('\n'))
        {
            builder.Append("data: ").Append(line).Append(lineEnding);
        }

        return builder.Append(lineEnding).ToString();
    }

    /// <summary>A comment line (<c>: text</c>) that a conforming reader ignores, for example a keep-alive.</summary>
    public static string Comment(string text) => ": " + text + Lf + Lf;

    /// <summary>The OpenAI/GLM terminator event, <c>data: [DONE]</c>.</summary>
    public static string Done() => Event(null, DonePayload);

    /// <summary>An OpenAI/GLM chat-completions stream: one <c>data: {chunk}</c> event per JSON chunk, then
    /// <c>data: [DONE]</c>.</summary>
    public static IReadOnlyList<string> OpenAi(params string[] jsonChunks)
        => [.. OpenAiWithoutDone(jsonChunks), Done()];

    /// <summary>An OpenAI/GLM stream that ends without <c>[DONE]</c> (a truncated upstream).</summary>
    public static IReadOnlyList<string> OpenAiWithoutDone(params string[] jsonChunks)
    {
        ArgumentNullException.ThrowIfNull(jsonChunks);
        return jsonChunks.Select(static chunk => Event(null, chunk)).ToArray();
    }

    /// <summary>An Anthropic Messages stream: one <c>event: {type}</c> + <c>data: {json}</c> event per pair, for
    /// example <c>("message_start", ...)</c>, <c>("content_block_delta", ...)</c>, <c>("message_stop", ...)</c>, or
    /// <c>("error", "{\"type\":\"error\",\"error\":{\"type\":\"overloaded_error\",...}}")</c>.</summary>
    public static IReadOnlyList<string> Anthropic(params (string EventName, string Json)[] events)
    {
        ArgumentNullException.ThrowIfNull(events);
        return events.Select(static e => Event(e.EventName, e.Json)).ToArray();
    }

    /// <summary>A Gemini <c>:streamGenerateContent?alt=sse</c> stream: one <c>data: {GenerateContentResponse}</c> event
    /// per JSON chunk, no terminator, LF line endings.</summary>
    public static IReadOnlyList<string> Gemini(params string[] jsonChunks)
    {
        ArgumentNullException.ThrowIfNull(jsonChunks);
        return jsonChunks.Select(static chunk => Event(null, chunk)).ToArray();
    }

    /// <summary>A Gemini stream framed with CRLF line endings, to prove a reader tolerates them.</summary>
    public static IReadOnlyList<string> GeminiCrlf(params string[] jsonChunks)
    {
        ArgumentNullException.ThrowIfNull(jsonChunks);
        return jsonChunks.Select(static chunk => Event(null, chunk, Crlf)).ToArray();
    }
}
