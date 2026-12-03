using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace Koan.Tests.AI.Unit.Specs.Resilience;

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
