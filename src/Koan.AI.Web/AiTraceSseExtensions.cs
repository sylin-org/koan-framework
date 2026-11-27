using System.Runtime.CompilerServices;
using System.Text.Json;
using Koan.AI;
using Koan.Core.Json;
using Koan.Web.Sse;
using Microsoft.AspNetCore.Mvc;

namespace Koan.AI.Web;

public static class AiTraceSseExtensions
{
    public static SseResult StreamAiTrace<T>(
        this ControllerBase controller,
        Func<CancellationToken, Task<T>> run,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(controller);
        ArgumentNullException.ThrowIfNull(run);

        return StreamAiTrace(run, ct);
    }

    public static SseResult StreamAiTrace<T>(
        Func<CancellationToken, Task<T>> run,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        return Sse.Stream(ToEnvelopes(run, ct));
    }

    private static async IAsyncEnumerable<SseEnvelope> ToEnvelopes<T>(
        Func<CancellationToken, Task<T>> run,
        CancellationToken callerCt,
        [EnumeratorCancellation] CancellationToken enumeratorCt = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(callerCt, enumeratorCt);
        await foreach (var evt in Ai.StreamTrace(run, linked.Token).WithCancellation(linked.Token).ConfigureAwait(false))
        {
            var payload = JsonSerializer.Serialize(evt, KoanJson.WireOptions);
            yield return new SseEnvelope(evt.Type, payload);
        }
    }
}
