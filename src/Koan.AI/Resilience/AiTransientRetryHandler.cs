using Koan.Core.Failures;
using System.Net;
using System.Text;

namespace Koan.AI.Resilience;

/// <summary>
/// Retries a hosted AI provider request that the provider answered with HTTP 429, 503, or Anthropic's 529, and nothing
/// else: no other status, no network exception, and never after a success, so a streaming response whose headers
/// arrived is handed to the caller untouched.
/// </summary>
/// <remarks>
/// <para>A 429 is not retried when its body (only when it is at most <c>8 KiB</c>) carries a vendor code that classifies
/// as Forbidden, Unauthenticated, or InvalidRequest: an exhausted quota or balance (<c>insufficient_quota</c>,
/// <c>billing_error</c>, <c>credit_balance_exhausted</c>, GLM <c>1113</c>/<c>1316</c>/<c>1317</c>) does not clear by
/// waiting. That response is returned at once with its body intact and replayable. A 429 with no such code, and every
/// 503 and 529, is retried.</para>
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

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                bool final;
                try
                {
                    final = await IsNonTransientRateLimit(response, cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    response.Dispose();
                    throw;
                }

                if (final)
                {
                    return response;
                }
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

    /// <summary>
    /// Whether a 429 is a final answer rather than a transient one: its vendor code, read by the same parser and
    /// classifier <see cref="AiProviderFailure"/> uses, classifies as <see cref="AdapterFailureKind.Forbidden"/>
    /// (an exhausted quota or balance), <see cref="AdapterFailureKind.Unauthenticated"/>, or
    /// <see cref="AdapterFailureKind.InvalidRequest"/>.
    /// </summary>
    /// <remarks>
    /// The body is buffered only when it lies entirely within <c>8 KiB</c>
    /// (<see cref="AiResilienceConstants.Limits.MaxErrorBodyBytes"/>): a declared <c>Content-Length</c> above the bound
    /// is never read, and an undeclared body is read for at most one byte past the bound. A body within the bound
    /// replaces <see cref="HttpResponseMessage.Content"/> with a replayable <see cref="ByteArrayContent"/> carrying the
    /// same bytes and every original content header (only <c>Content-Length</c> is recomputed from the bytes), so a
    /// connector that reads the response afterwards sees exactly what the provider sent. An empty body, a body over the
    /// bound, an unreadable body, or one with no recognised vendor code is not classified and the 429 is retried as
    /// before; such a response is discarded by the retry, so a partially read prefix never reaches a caller.
    /// </remarks>
    private static async Task<bool> IsNonTransientRateLimit(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var original = response.Content;
        var bound = AiResilienceConstants.Limits.MaxErrorBodyBytes;
        if (original.Headers.ContentLength is { } declared && (declared <= 0 || declared > bound))
        {
            return false;
        }

        var buffer = new byte[bound + 1];
        var total = 0;
        try
        {
            await using var stream = await original.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            while (total < buffer.Length)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(total), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                total += read;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
        {
            return false;
        }

        if (total == 0 || total > bound)
        {
            return false;
        }

        var replacement = new ByteArrayContent(buffer, 0, total);
        foreach (var header in original.Headers)
        {
            if (!string.Equals(header.Key, AiResilienceConstants.Headers.ContentLength, StringComparison.OrdinalIgnoreCase))
            {
                replacement.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        response.Content = replacement;
        original.Dispose();

        var detail = AiProviderErrorDetail.Parse(Encoding.UTF8.GetString(buffer, 0, total));
        return AiProviderFailure.Classify(response.StatusCode, detail) is
            AdapterFailureKind.Forbidden or
            AdapterFailureKind.Unauthenticated or
            AdapterFailureKind.InvalidRequest;
    }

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
