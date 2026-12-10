using System.Runtime.CompilerServices;
using Koan.Web.Sse;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Koan.AI.Web.Controllers;

/// <summary>
/// The result of <c>POST /ai/chat/stream</c>. It reads the first text delta before any response byte is written, so
/// a provider failure that arrives before the stream opens (a non-2xx upstream answer: 401, 429, 503, ...) is answered
/// with the Problem <see cref="AiFailureProblem"/> defines instead of an empty <c>200 text/event-stream</c>. Once the
/// first delta exists the remaining deltas stream through <see cref="Sse.Stream{T}"/> unchanged; a failure after that
/// point ends the stream, because its status line is already sent.
/// </summary>
internal sealed class AiPrimedStreamResult(IAsyncEnumerable<string> source) : IActionResult
{
    private readonly IAsyncEnumerable<string> _source = source ?? throw new ArgumentNullException(nameof(source));

    public async Task ExecuteResultAsync(ActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var http = context.HttpContext;
        var reading = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted);
        var lease = new SourceLease(_source.GetAsyncEnumerator(reading.Token), reading);
        try
        {
            bool hasFirst;
            try
            {
                hasFirst = await lease.Enumerator.MoveNextAsync().ConfigureAwait(false);
            }
            catch (Exception exception) when (!http.Response.HasStarted && AiFailureProblem.Find(exception) is { } failure)
            {
                var environment = http.RequestServices.GetService<IHostEnvironment>();
                http.RequestServices.GetService<ILogger<AiPrimedStreamResult>>()?.LogWarning(
                    "AI node '{Node}' failed as {Kind} ({NativeCode}) before the stream opened: {Message}",
                    failure.NodeId,
                    failure.Kind,
                    failure.NativeCode,
                    failure.Message);
                await AiFailureProblem.ToResult(failure, http, environment).ExecuteResultAsync(context).ConfigureAwait(false);
                return;
            }
            catch (Exception exception) when (!http.Response.HasStarted && AiFailureProblem.FindRefusal(exception) is { } refusal)
            {
                // AI-0050: a caller's prompt the router would not send answers the same Problem as POST /ai/chat.
                await AiFailureProblem.ToResult(refusal).ExecuteResultAsync(context).ConfigureAwait(false);
                return;
            }

            var first = hasFirst ? lease.Enumerator.Current : null;
            await Sse.Stream(Replay(lease, hasFirst, first)).ExecuteResultAsync(context).ConfigureAwait(false);
        }
        finally
        {
            await lease.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Yields the primed first delta, then the rest of the same enumerator; cancellation of the SSE writer
    /// is forwarded to the source read.</summary>
    private static async IAsyncEnumerable<string> Replay(
        SourceLease lease,
        bool hasFirst,
        string? first,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var forward = cancellationToken.Register(static state => ((SourceLease)state!).Cancel(), lease);
        try
        {
            if (!hasFirst)
            {
                yield break;
            }

            yield return first!;
            while (await lease.Enumerator.MoveNextAsync().ConfigureAwait(false))
            {
                yield return lease.Enumerator.Current;
            }
        }
        finally
        {
            forward.Dispose();
            await lease.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Owns the source enumerator and its cancellation; disposal happens exactly once, whichever path ends first.</summary>
    private sealed class SourceLease(IAsyncEnumerator<string> enumerator, CancellationTokenSource reading) : IAsyncDisposable
    {
        private int _disposed;

        public IAsyncEnumerator<string> Enumerator { get; } = enumerator;

        public void Cancel()
        {
            if (Volatile.Read(ref _disposed) == 0)
            {
                try { reading.Cancel(); }
                catch (ObjectDisposedException) { }
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            try
            {
                await Enumerator.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                reading.Dispose();
            }
        }
    }
}
