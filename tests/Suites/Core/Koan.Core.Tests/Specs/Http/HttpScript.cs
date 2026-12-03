using System.Net;
using System.Text;
using Microsoft.Extensions.Time.Testing;

namespace Koan.Tests.Core.Unit.Specs.Http;

/// <summary>An in-memory transport answering scripted steps in order, recording what each send carried and when.</summary>
internal sealed class HttpScript(TimeProvider clock, params Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>[] steps) : HttpMessageHandler
{
    private readonly Queue<Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>> _steps = new(steps);

    public List<Sent> Sends { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        Sends.Add(new Sent(request.Method, request.RequestUri!, body, clock.GetUtcNow(),
            request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase)));
        if (!_steps.TryDequeue(out var next))
        {
            throw new InvalidOperationException($"No scripted answer left for send #{Sends.Count}.");
        }

        var response = await next(request, cancellationToken);
        response.RequestMessage ??= request;
        return response;
    }

    public static Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Answer(
        int status,
        string? body = null,
        Action<HttpResponseMessage>? configure = null)
        => (_, _) =>
        {
            var response = new HttpResponseMessage((HttpStatusCode)status)
            {
                Content = new StringContent(body ?? string.Empty, Encoding.UTF8, "application/json")
            };
            configure?.Invoke(response);
            return Task.FromResult(response);
        };

    public static Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Refuse()
        => (_, _) => Task.FromException<HttpResponseMessage>(new HttpRequestException("Connection refused (scripted)."));

    /// <summary>Never answers until the send is cancelled.</summary>
    public static Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Stall()
        => async (_, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            throw new InvalidOperationException("unreachable");
        };
}

internal sealed record Sent(HttpMethod Method, Uri Uri, string? Body, DateTimeOffset At, IReadOnlyDictionary<string, string> Headers);

internal static class FakeClock
{
    public static FakeTimeProvider Start() => new(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));

    /// <summary>Advances <paramref name="clock"/> in steps until <paramref name="task"/> completes, so every wait and
    /// deadline on it runs without real sleeping.</summary>
    public static async Task<T> Drive<T>(this FakeTimeProvider clock, Task<T> task, TimeSpan? step = null)
    {
        var by = step ?? TimeSpan.FromMilliseconds(500);
        for (var turns = 0; !task.IsCompleted; turns++)
        {
            if (turns > 10_000)
            {
                throw new TimeoutException("The call did not complete while the fake clock advanced.");
            }

            await Task.Yield();
            await Task.Delay(1, TestContext.Current.CancellationToken);
            if (!task.IsCompleted)
            {
                clock.Advance(by);
            }
        }

        return await task;
    }
}
