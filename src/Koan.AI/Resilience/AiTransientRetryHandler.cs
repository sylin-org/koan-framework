using System.Net;

namespace Koan.AI.Resilience;

/// <summary>
/// Retries a hosted AI provider request that the provider answered with HTTP 429, 503, or Anthropic's 529, and nothing
/// else: no other status, no network exception, and never after a success, so a streaming response whose headers
/// arrived is handed to the caller untouched.
/// </summary>
/// <remarks>
/// <para>Each wait is the provider's <c>Retry-After</c> (delta-seconds or HTTP-date, then <c>retry-after-ms</c>) or,
/// without one, <see cref="AiRetryOptions.BaseDelayMilliseconds"/> doubled per retry; every wait is capped by
/// <see cref="AiRetryOptions.MaxDelaySeconds"/>. At most <see cref="AiRetryOptions.MaxAttempts"/> sends are made.</para>
/// <para>A request is retried only while its content can be replayed: no content, <see cref="ByteArrayContent"/>
/// (including <see cref="StringContent"/> and <see cref="FormUrlEncodedContent"/>), <see cref="ReadOnlyMemoryContent"/>,
/// or a <see cref="MultipartContent"/> whose parts are all replayable. A <see cref="StreamContent"/> body is sent once.</para>
/// <para>Waits run through the injected <see cref="TimeProvider"/> and observe the request's cancellation token, so
/// <see cref="HttpClient.Timeout"/> bounds the whole exchange including waits. The number of sends is recorded on
/// the request so <see cref="AiProviderFailure"/> can report it.</para>
/// </remarks>
public sealed class AiTransientRetryHandler : DelegatingHandler
{
    private readonly bool _enabled;
    private readonly int _maxAttempts;
    private readonly TimeSpan _maxDelay;
    private readonly TimeSpan _baseDelay;
    private readonly TimeProvider _timeProvider;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    /// <summary>Creates a retry handler that waits on <see cref="TimeProvider.System"/>. Set
    /// <see cref="DelegatingHandler.InnerHandler"/> before use, or use <see cref="AiHttpClientFactory"/>.</summary>
    /// <param name="options">The retry policy; its values are copied, so later changes do not affect this handler.</param>
    public AiTransientRetryHandler(AiRetryOptions options)
        : this(options, TimeProvider.System)
    {
    }

    /// <summary>Creates a retry handler that reads the clock and waits through <paramref name="timeProvider"/>.</summary>
    /// <param name="options">The retry policy; its values are copied, so later changes do not affect this handler.</param>
    /// <param name="timeProvider">The clock used for HTTP-date <c>Retry-After</c> values and for waiting.</param>
    public AiTransientRetryHandler(AiRetryOptions options, TimeProvider timeProvider)
        : this(options, timeProvider, delay: null)
    {
    }

    /// <summary>Test seam: <paramref name="delay"/> replaces the wait (it must honour the token); null waits through
    /// <paramref name="timeProvider"/>.</summary>
    internal AiTransientRetryHandler(
        AiRetryOptions options,
        TimeProvider timeProvider,
        Func<TimeSpan, CancellationToken, Task>? delay)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _enabled = options.Enabled;
        _maxAttempts = Math.Clamp(options.MaxAttempts, AiResilienceConstants.Limits.MinAttempts, AiResilienceConstants.Limits.MaxAttempts);
        _maxDelay = TimeSpan.FromSeconds(Math.Clamp(options.MaxDelaySeconds, AiResilienceConstants.Limits.MinDelaySeconds, AiResilienceConstants.Limits.MaxDelaySeconds));
        _baseDelay = TimeSpan.FromMilliseconds(Math.Clamp(options.BaseDelayMilliseconds, AiResilienceConstants.Limits.MinBaseDelayMilliseconds, AiResilienceConstants.Limits.MaxBaseDelayMilliseconds));
        _timeProvider = timeProvider;
        _delay = delay ?? new Func<TimeSpan, CancellationToken, Task>(DelayThroughClock);
    }

    private Task DelayThroughClock(TimeSpan wait, CancellationToken cancellationToken)
        => Task.Delay(wait, _timeProvider, cancellationToken);

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var replayable = IsReplayable(request.Content);
        var attempt = 1;
        while (true)
        {
            request.Options.Set(AiProviderFailure.AttemptsOption, attempt);
            var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);

            if (!_enabled || !replayable || attempt >= _maxAttempts || !IsTransient(response.StatusCode))
            {
                return response;
            }

            var wait = ComputeDelay(response, attempt);
            response.Dispose();
            await _delay(wait, cancellationToken).ConfigureAwait(false);
            attempt++;
        }
    }

    /// <summary>Whether <paramref name="status"/> is one this handler retries: 429, 503, or 529.</summary>
    internal static bool IsTransient(HttpStatusCode status)
        => status is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable ||
           (int)status == AiResilienceConstants.TransientStatus.Overloaded;

    /// <summary>Whether <paramref name="content"/> can be serialized again for a second send.</summary>
    internal static bool IsReplayable(HttpContent? content) => content switch
    {
        null => true,
        ByteArrayContent => true,
        ReadOnlyMemoryContent => true,
        MultipartContent multipart => multipart.All(IsReplayable),
        _ => false
    };

    private TimeSpan ComputeDelay(HttpResponseMessage response, int failedAttempts)
    {
        var requested = AiRetryAfter.Read(response, _timeProvider.GetUtcNow());
        var wait = requested ?? Backoff(failedAttempts);
        return wait > _maxDelay ? _maxDelay : wait;
    }

    private TimeSpan Backoff(int failedAttempts)
    {
        var exponent = Math.Max(0, failedAttempts - 1);
        var milliseconds = _baseDelay.TotalMilliseconds * Math.Pow(2, exponent);
        return milliseconds >= _maxDelay.TotalMilliseconds ? _maxDelay : TimeSpan.FromMilliseconds(milliseconds);
    }
}
