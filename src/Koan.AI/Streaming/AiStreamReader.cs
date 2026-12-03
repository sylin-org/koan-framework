using System.Runtime.CompilerServices;
using System.Text;

namespace Koan.AI.Streaming;

/// <summary>
/// Frames a streamed answer into events (Ai§5 T1), over an HTTP body or any line source such as a process's stdout.
/// It owns the read loop, so a cancelled stream throws <see cref="OperationCanceledException"/> rather than ending
/// quietly, and no adapter writes a loop of its own.
/// </summary>
/// <remarks>
/// Server-sent events: <c>event:</c> names the next event, <c>data:</c> lines join with a newline, a blank line (or the
/// end of the body) dispatches, a line starting with <c>:</c> is a comment, <c>id:</c> and <c>retry:</c> are ignored,
/// and <c>data: [DONE]</c> ends the stream. JSON lines: each non-blank line is one event. Whether an event's data is
/// readable is decided where it is read (<see cref="AiStreamEvent.Read{T}"/>), which fails rather than skips.
/// </remarks>
public static class AiStreamReader
{
    private const string Done = "[DONE]";

    /// <summary>Reads the events of a streamed HTTP answer.</summary>
    /// <param name="response">The response whose success headers arrived.</param>
    /// <param name="framing">How the provider frames events.</param>
    /// <param name="ct">Cancels the read; a cancelled read throws.</param>
    public static async IAsyncEnumerable<AiStreamEvent> Read(
        HttpResponseMessage response,
        AiStreamFraming framing,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(response);

        await using var body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var lines = new StreamReader(body, Encoding.UTF8);
        await foreach (var item in Read(lines, framing, ct).ConfigureAwait(false))
        {
            yield return item;
        }
    }

    /// <summary>Reads the events of a line source.</summary>
    /// <param name="lines">The source, read to its end.</param>
    /// <param name="framing">How the source frames events.</param>
    /// <param name="ct">Cancels the read; a cancelled read throws.</param>
    public static async IAsyncEnumerable<AiStreamEvent> Read(
        TextReader lines,
        AiStreamFraming framing,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(lines);

        string? name = null;
        StringBuilder? data = null;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var line = await lines.ReadLineAsync(ct).ConfigureAwait(false);

            if (framing == AiStreamFraming.JsonLines)
            {
                if (line is null)
                {
                    yield break;
                }

                if (!string.IsNullOrWhiteSpace(line))
                {
                    yield return new AiStreamEvent(null, line.Trim());
                }

                continue;
            }

            if (line is null || line.Length == 0)
            {
                if (data is not null)
                {
                    var payload = data.ToString();
                    if (payload == Done)
                    {
                        yield break;
                    }

                    yield return new AiStreamEvent(name, payload);
                }

                if (line is null)
                {
                    yield break;
                }

                name = null;
                data = null;
                continue;
            }

            if (line[0] == ':')
            {
                continue;
            }

            var colon = line.IndexOf(':');
            var field = colon < 0 ? line : line[..colon];
            var value = colon < 0 ? "" : line[(colon + 1)..];
            if (value.StartsWith(' '))
            {
                value = value[1..];
            }

            if (field == "event")
            {
                name = value.Trim();
            }
            else if (field == "data")
            {
                data = data is null ? new StringBuilder(value.Trim()) : data.Append('\n').Append(value.Trim());
            }
        }
    }
}
