using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Text;

namespace Koan.AI.Resilience;

/// <summary>
/// The one place hosted AI connectors turn a provider failure into an <see cref="AiProviderException"/>. Connectors
/// call <see cref="EnsureSuccess(HttpResponseMessage, string, string, CancellationToken)"/> (or
/// <see cref="Create(HttpResponseMessage, string, string, string?)"/> when they already read the body) instead of
/// <see cref="HttpResponseMessage.EnsureSuccessStatusCode"/>, and
/// <see cref="TryCreateFromStreamEvent(string, string, string?, string?, out AiProviderException?)"/> for error events that arrive
/// inside a 200 server-sent-event stream.
/// </summary>
/// <remarks>
/// At most <c>8 KiB</c> of an error body is read. The vendor error is extracted from the OpenAI
/// (<c>{error:{message,type,code}}</c>), Anthropic (<c>{type:"error",error:{type,message}}</c>), and Gemini
/// (<c>{error:{code,message,status,details}}</c>) shapes; any other shape is tolerated and classified by status alone.
/// The vendor code and message are bounded to 240 characters and redacted: the exact credential values the request
/// carried (<c>Authorization</c>, <c>x-api-key</c>, <c>x-goog-api-key</c>, <c>api-key</c>, <c>?key=</c>) and anything
/// key-shaped are replaced, so neither <see cref="Exception.Message"/> nor <see cref="Exception.ToString"/> can carry a
/// credential. The body itself is never attached to the exception.
/// </remarks>
public static class AiProviderFailure
{
    /// <summary>The request option <see cref="AiTransientRetryHandler"/> uses to record how many sends a request took.</summary>
    internal static readonly HttpRequestOptionsKey<int> AttemptsOption = new("Koan.AI.Resilience.Attempts");

    /// <summary>
    /// Returns when <paramref name="response"/> succeeded; otherwise reads a bounded prefix of its body and throws the
    /// classified <see cref="AiProviderException"/>.
    /// </summary>
    /// <param name="response">The provider response.</param>
    /// <param name="provider">The provider id (for example <c>openai</c>); it is the exception's <see cref="AiProviderException.Provider"/>.</param>
    /// <param name="setupHint">The connector's corrective sentence naming the configuration key or environment variable
    /// (its <c>Constants.Adapter.SetupHint</c>). It must not contain a credential.</param>
    /// <param name="ct">Cancels reading the error body.</param>
    /// <exception cref="AiProviderException">The response status is not a success.</exception>
    public static async Task EnsureSuccess(
        HttpResponseMessage response,
        string provider,
        string setupHint,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        throw await Create(response, provider, setupHint, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Builds (does not throw) the classified <see cref="AiProviderException"/> for a failed response, reading at most
    /// a bounded prefix of its body.
    /// </summary>
    /// <param name="response">The failed provider response.</param>
    /// <param name="provider">The provider id.</param>
    /// <param name="setupHint">The connector's corrective configuration sentence.</param>
    /// <param name="ct">Cancels reading the error body.</param>
    public static async Task<AiProviderException> Create(
        HttpResponseMessage response,
        string provider,
        string setupHint,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(response);
        var body = await ReadBoundedBody(response, ct).ConfigureAwait(false);
        return Create(response, provider, setupHint, body);
    }

    /// <summary>
    /// Builds (does not throw) the classified <see cref="AiProviderException"/> for a failed response whose body the
    /// connector already read. Only a bounded prefix of <paramref name="body"/> is inspected.
    /// </summary>
    /// <param name="response">The failed provider response (status, <c>Retry-After</c>, and the originating request are read).</param>
    /// <param name="provider">The provider id.</param>
    /// <param name="setupHint">The connector's corrective configuration sentence.</param>
    /// <param name="body">The error body text, or null when none was read.</param>
    public static AiProviderException Create(
        HttpResponseMessage response,
        string provider,
        string setupHint,
        string? body)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);

        var bounded = body is { Length: > AiResilienceConstants.Limits.MaxErrorBodyBytes }
            ? body[..AiResilienceConstants.Limits.MaxErrorBodyBytes]
            : body;
        var detail = AiProviderErrorDetail.Parse(bounded);
        var status = response.StatusCode;
        var kind = Classify(status, detail);
        var retryAfter = AiRetryAfter.Read(response, TimeProvider.System.GetUtcNow()) ?? detail.RetryDelay;
        var attempts = response.RequestMessage is { } request &&
                       request.Options.TryGetValue(AttemptsOption, out var recorded)
            ? recorded
            : 1;

        var secrets = AiSecretRedactor.CollectSecrets(response.RequestMessage);
        return Build(provider, setupHint, kind, status, detail, retryAfter, attempts, secrets, streamed: false);
    }

    /// <summary>
    /// Recognises a provider error delivered inside a successful server-sent-event stream and builds the classified
    /// exception: an event named <c>error</c> (Anthropic <c>event: error</c>), or a data payload whose root carries an
    /// <c>error</c> member (OpenAI/GLM <c>data: {"error":{...}}</c>, Gemini <c>data: {"error":{...}}</c>). Ordinary
    /// content events return false. Anthropic <c>overloaded_error</c> classifies as
    /// <see cref="AiProviderFailureKind.Overloaded"/>.
    /// </summary>
    /// <param name="provider">The provider id.</param>
    /// <param name="setupHint">The connector's corrective configuration sentence.</param>
    /// <param name="eventName">The SSE <c>event:</c> field, or null when the stream does not name events.</param>
    /// <param name="data">The SSE <c>data:</c> payload.</param>
    /// <param name="exception">The classified failure when this returns true.</param>
    /// <returns>True when the event is a provider error.</returns>
    public static bool TryCreateFromStreamEvent(
        string provider,
        string setupHint,
        string? eventName,
        string? data,
        [NotNullWhen(true)] out AiProviderException? exception)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        exception = null;

        var namedError = string.Equals(eventName?.Trim(), AiResilienceConstants.Json.ErrorEvent, StringComparison.OrdinalIgnoreCase);
        var bounded = data is { Length: > AiResilienceConstants.Limits.MaxErrorBodyBytes }
            ? data[..AiResilienceConstants.Limits.MaxErrorBodyBytes]
            : data;
        var detail = AiProviderErrorDetail.Parse(bounded);
        if (!namedError && detail.IsEmpty)
        {
            return false;
        }

        HttpStatusCode? embeddedStatus = detail.Code is { } code &&
                                         int.TryParse(code, NumberStyles.None, CultureInfo.InvariantCulture, out var numeric) &&
                                         numeric is >= AiResilienceConstants.Limits.MinErrorStatus and <= AiResilienceConstants.Limits.MaxErrorStatus
            ? (HttpStatusCode)numeric
            : null;
        var kind = Classify(embeddedStatus, detail);
        var status = embeddedStatus ?? StatusFor(kind);

        exception = Build(provider, setupHint, kind, status, detail, detail.RetryDelay, attempts: 1, Array.Empty<string>(), streamed: true);
        return true;
    }

    /// <summary>
    /// Classifies a failure by vendor code first and HTTP status second. Vendor codes that decide the kind regardless
    /// of status: <c>overloaded_error</c>/<c>UNAVAILABLE</c> (Overloaded); <c>rate_limit_error</c>/<c>rate_limit_exceeded</c>/
    /// <c>RESOURCE_EXHAUSTED</c> (RateLimited); <c>authentication_error</c>/<c>invalid_api_key</c>/<c>UNAUTHENTICATED</c>/
    /// <c>API_KEY_INVALID</c> (Unauthenticated); <c>permission_error</c>/<c>PERMISSION_DENIED</c>/<c>insufficient_quota</c>/
    /// <c>billing_error</c>/<c>credit_balance_exhausted</c> and GLM <c>1113</c>/<c>1316</c>/<c>1317</c> (Forbidden). Otherwise 401 Unauthenticated, 403 Forbidden, 404 NotFound, 429 RateLimited,
    /// 503 and 529 Overloaded, 400/409/413/415/422 InvalidRequest, anything else Upstream.
    /// </summary>
    /// <param name="statusCode">The HTTP status, or null for a stream error without one.</param>
    /// <param name="vendorCode">A vendor error code, type, status, or reason; null when none.</param>
    public static AiProviderFailureKind Classify(HttpStatusCode? statusCode, string? vendorCode)
        => ClassifyIdentifiers(statusCode, vendorCode is null ? Array.Empty<string>() : new[] { vendorCode });

    internal static AiProviderFailureKind Classify(HttpStatusCode? statusCode, AiProviderErrorDetail detail)
        => ClassifyIdentifiers(statusCode, detail.Identifiers());

    private static AiProviderFailureKind ClassifyIdentifiers(HttpStatusCode? statusCode, IEnumerable<string> identifiers)
    {
        foreach (var identifier in identifiers)
        {
            if (Matches(AiResilienceConstants.VendorCodes.Overloaded, identifier)) return AiProviderFailureKind.Overloaded;
            if (Matches(AiResilienceConstants.VendorCodes.RateLimited, identifier)) return AiProviderFailureKind.RateLimited;
            if (Matches(AiResilienceConstants.VendorCodes.Unauthenticated, identifier)) return AiProviderFailureKind.Unauthenticated;
            if (Matches(AiResilienceConstants.VendorCodes.Forbidden, identifier)) return AiProviderFailureKind.Forbidden;
        }

        if (statusCode is not { } status)
        {
            return AiProviderFailureKind.Upstream;
        }

        if ((int)status == AiResilienceConstants.TransientStatus.Overloaded)
        {
            return AiProviderFailureKind.Overloaded;
        }

        return status switch
        {
            HttpStatusCode.Unauthorized => AiProviderFailureKind.Unauthenticated,
            HttpStatusCode.Forbidden => AiProviderFailureKind.Forbidden,
            HttpStatusCode.NotFound => AiProviderFailureKind.NotFound,
            HttpStatusCode.TooManyRequests => AiProviderFailureKind.RateLimited,
            HttpStatusCode.ServiceUnavailable => AiProviderFailureKind.Overloaded,
            HttpStatusCode.BadRequest or
                HttpStatusCode.Conflict or
                HttpStatusCode.RequestEntityTooLarge or
                HttpStatusCode.UnsupportedMediaType or
                HttpStatusCode.UnprocessableEntity => AiProviderFailureKind.InvalidRequest,
            _ => AiProviderFailureKind.Upstream
        };
    }

    private static bool Matches(string[] codes, string identifier)
        => codes.Contains(identifier.Trim(), StringComparer.OrdinalIgnoreCase);

    private static HttpStatusCode? StatusFor(AiProviderFailureKind kind) => kind switch
    {
        AiProviderFailureKind.Unauthenticated => HttpStatusCode.Unauthorized,
        AiProviderFailureKind.Forbidden => HttpStatusCode.Forbidden,
        AiProviderFailureKind.RateLimited => HttpStatusCode.TooManyRequests,
        AiProviderFailureKind.Overloaded => HttpStatusCode.ServiceUnavailable,
        AiProviderFailureKind.InvalidRequest => HttpStatusCode.BadRequest,
        AiProviderFailureKind.NotFound => HttpStatusCode.NotFound,
        _ => null
    };

    private static AiProviderException Build(
        string provider,
        string setupHint,
        AiProviderFailureKind kind,
        HttpStatusCode? status,
        AiProviderErrorDetail detail,
        TimeSpan? retryAfter,
        int attempts,
        IReadOnlyCollection<string> secrets,
        bool streamed)
    {
        var limit = AiResilienceConstants.Limits.MaxProviderTextLength;
        var code = AiSecretRedactor.Redact(detail.PrimaryCode, secrets, limit);
        var vendorMessage = AiSecretRedactor.Redact(detail.Message, secrets, limit);
        var hint = AiSecretRedactor.Redact(setupHint, secrets, limit);

        var meaning = streamed && kind == AiProviderFailureKind.Upstream
            ? AiResilienceConstants.Messages.StreamFailure
            : kind switch
            {
                AiProviderFailureKind.Unauthenticated => AiResilienceConstants.Messages.Unauthenticated,
                AiProviderFailureKind.Forbidden => AiResilienceConstants.Messages.Forbidden,
                AiProviderFailureKind.RateLimited => AiResilienceConstants.Messages.RateLimited,
                AiProviderFailureKind.Overloaded => AiResilienceConstants.Messages.Overloaded,
                AiProviderFailureKind.InvalidRequest => AiResilienceConstants.Messages.InvalidRequest,
                AiProviderFailureKind.NotFound => AiResilienceConstants.Messages.NotFound,
                _ => AiResilienceConstants.Messages.Upstream
            };

        var message = new StringBuilder()
            .Append("AI provider '").Append(provider).Append("' ").Append(meaning)
            .Append(" (");
        message.Append(status is { } s
            ? string.Create(CultureInfo.InvariantCulture, $"HTTP {(int)s}")
            : "stream error");
        if (streamed && status is not null)
        {
            message.Append(" in stream");
        }

        if (code is not null)
        {
            message.Append(", ").Append(code);
        }

        if (vendorMessage is not null)
        {
            message.Append(": ").Append(vendorMessage);
        }

        message.Append("). ");

        switch (kind)
        {
            case AiProviderFailureKind.Unauthenticated:
            case AiProviderFailureKind.Forbidden:
                message.Append(hint ?? AiResilienceConstants.Messages.Unconfigured);
                break;
            case AiProviderFailureKind.RateLimited:
            case AiProviderFailureKind.Overloaded:
                message.Append(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Koan sent the request {attempts} time(s); transient retries are bounded by {AiRetryOptions.SectionPath}:MaxAttempts and MaxDelaySeconds."));
                if (retryAfter is { } wait)
                {
                    message.Append(string.Create(CultureInfo.InvariantCulture, $" The provider asked to wait {Math.Ceiling(wait.TotalSeconds):0} s."));
                }

                break;
            case AiProviderFailureKind.InvalidRequest:
            case AiProviderFailureKind.NotFound:
                message.Append("Check the requested model id and the provider's DefaultModel and request options.");
                break;
            default:
                message.Append("Koan retries only HTTP 429, 503, and 529; this failure was not retried.");
                break;
        }

        return new AiProviderException(
            provider,
            kind,
            status,
            message.ToString(),
            retryAfter,
            code,
            vendorMessage,
            attempts);
    }

    private static async Task<string?> ReadBoundedBody(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var buffer = new byte[AiResilienceConstants.Limits.MaxErrorBodyBytes];
            var total = 0;
            while (total < buffer.Length)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(total), ct).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                total += read;
            }

            return total == 0 ? null : Encoding.UTF8.GetString(buffer, 0, total);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
        {
            return null;
        }
    }
}
