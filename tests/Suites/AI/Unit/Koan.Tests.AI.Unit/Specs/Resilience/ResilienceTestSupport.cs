using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace Koan.Tests.AI.Unit.Specs.Resilience;

/// <summary>A clock frozen at one instant; the retry handler reads "now" from it for HTTP-date <c>Retry-After</c>.
/// (The unit project does not reference Microsoft.Extensions.TimeProvider.Testing.)</summary>
internal sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

/// <summary>A frozen clock that records every timer due time it is asked for and fires each timer at once on the pool,
/// so a wait that really runs through <see cref="TimeProvider"/> is observable without any real sleeping.</summary>
internal sealed class TimerRecordingTimeProvider(DateTimeOffset now) : TimeProvider
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<TimeSpan> _dueTimes = new();

    /// <summary>Every timer due time requested so far, in order.</summary>
    public IReadOnlyList<TimeSpan> DueTimes => _dueTimes.ToArray();

    public override DateTimeOffset GetUtcNow() => now;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);
        _dueTimes.Enqueue(dueTime);

        // Fire on the pool rather than inline, so the caller has finished constructing whatever owns the timer.
        ThreadPool.QueueUserWorkItem(static s =>
        {
            var (cb, st) = ((TimerCallback, object?))s!;
            cb(st);
        }, (callback, state));
        return new FiredTimer();
    }

    private sealed class FiredTimer : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => false;

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

/// <summary>An in-memory transport answering scripted responses in order and recording what each send carried.</summary>
internal sealed class ScriptedHandler(params Func<HttpRequestMessage, HttpResponseMessage>[] script) : HttpMessageHandler
{
    private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> _script = new(script);

    public List<RecordedSend> Sends { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        Sends.Add(new RecordedSend(request.Method, request.RequestUri, body));

        if (!_script.TryDequeue(out var next))
        {
            throw new InvalidOperationException($"No scripted response left for send #{Sends.Count}.");
        }

        var response = next(request);
        response.RequestMessage = request;
        return response;
    }

    public static Func<HttpRequestMessage, HttpResponseMessage> Answer(int status, string? body = null, Action<HttpResponseMessage>? configure = null)
        => _ =>
        {
            var response = new HttpResponseMessage((HttpStatusCode)status)
            {
                Content = new StringContent(body ?? string.Empty, Encoding.UTF8, "application/json")
            };
            configure?.Invoke(response);
            return response;
        };

    public static Func<HttpRequestMessage, HttpResponseMessage> RetryAfterSeconds(int status, int seconds)
        => Answer(status, configure: response => response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds)));

    public static Func<HttpRequestMessage, HttpResponseMessage> RetryAfterDate(int status, DateTimeOffset date)
        => Answer(status, configure: response => response.Headers.RetryAfter = new RetryConditionHeaderValue(date));
}

internal sealed record RecordedSend(HttpMethod Method, Uri? Uri, string? Body);

/// <summary>A response body whose length is not declared (as with a chunked wire answer), recording its disposal.</summary>
internal sealed class UnsizedContent : HttpContent
{
    private readonly byte[] _bytes;

    public UnsizedContent(byte[] bytes, string mediaType)
    {
        _bytes = bytes;
        Headers.ContentType = new MediaTypeHeaderValue(mediaType) { CharSet = Encoding.UTF8.WebName };
    }

    public bool Disposed { get; private set; }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        => stream.WriteAsync(_bytes).AsTask();

    protected override bool TryComputeLength(out long length)
    {
        length = 0;
        return false;
    }

    protected override void Dispose(bool disposing)
    {
        Disposed = true;
        base.Dispose(disposing);
    }
}

/// <summary>A response body of undeclared length that never produces a byte until the read is cancelled.</summary>
internal sealed class StalledContent : HttpContent
{
    private readonly TaskCompletionSource _reading = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes when a reader has started waiting for the body.</summary>
    public Task Reading => _reading.Task;

    public bool Disposed { get; private set; }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        => Stall(CancellationToken.None);

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        => Stall(cancellationToken);

    protected override Task<Stream> CreateContentReadStreamAsync()
        => CreateContentReadStreamAsync(CancellationToken.None);

    protected override async Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken)
    {
        await Stall(cancellationToken);
        return Stream.Null;
    }

    private async Task Stall(CancellationToken cancellationToken)
    {
        _reading.TrySetResult();
        var stalled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var registration = cancellationToken.Register(() => stalled.TrySetCanceled(cancellationToken));
        await stalled.Task;
    }

    protected override bool TryComputeLength(out long length)
    {
        length = 0;
        return false;
    }

    protected override void Dispose(bool disposing)
    {
        Disposed = true;
        base.Dispose(disposing);
    }
}

/// <summary>The retry handler's wait seam: records each requested wait and completes it at once, or blocks until
/// cancelled when <see cref="BlockUntilCancelled"/> is set.</summary>
internal sealed class RecordingDelay
{
    private readonly TaskCompletionSource _waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public List<TimeSpan> Waits { get; } = [];

    public bool BlockUntilCancelled { get; init; }

    /// <summary>Completes when the handler has entered its first wait.</summary>
    public Task Waiting => _waiting.Task;

    public Task Delay(TimeSpan wait, CancellationToken cancellationToken)
    {
        Waits.Add(wait);
        _waiting.TrySetResult();
        if (!BlockUntilCancelled)
        {
            return Task.CompletedTask;
        }

        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        cancellationToken.Register(() => blocked.TrySetCanceled(cancellationToken));
        return blocked.Task;
    }
}
