using Koan.AI.Contracts.Models;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Http;
using Koan.Core.Nodes;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Text;

namespace Koan.AI.Resilience;

/// <summary>
/// The one place hosted AI connectors turn a provider failure into core's <see cref="AdapterFailureException"/>,
/// naming the provider's node (<see cref="NodeIdOf"/>). A connector's
/// <see cref="AdapterHttp"/> is built from <see cref="Profile"/>, which reads the vendor's error codes, classifies them
/// through one map, and builds the exception with <see cref="Create(HttpFailure, string, string)"/>; the connector calls
/// <see cref="TryCreateFromStreamEvent(string, string, string?, string?, out AdapterFailureException?)"/> for error events
/// that arrive inside a 200 server-sent-event stream.
/// </summary>
/// <remarks>
/// <see cref="AdapterHttp"/> captures at most <c>8 KiB</c> of an error body with the request's credential headers and
/// query keys removed. The vendor error is extracted from the OpenAI (<c>{error:{message,type,code}}</c>), Anthropic
/// (<c>{type:"error",error:{type,message}}</c>), and Gemini (<c>{error:{code,message,status,details}}</c>) shapes; any
/// other shape is tolerated and classified by status alone. The vendor code and message are bounded to 240 characters
/// and redacted, so neither <see cref="Exception.Message"/> nor <see cref="Exception.ToString"/> can carry a credential.
/// The body itself is never attached to the exception.
/// </remarks>
public static class AiFailure
{
    /// <summary>
    /// The HTTP profile every hosted AI connector shares: the timeout, the retry bounds from <c>Koan:Ai:Retry</c>, the
    /// credential headers and query keys that never reach a capture, the vendor and status map, and this type's
    /// exception. The connector adds where its credential goes (<see cref="HttpProfile.CredentialHeader"/>).
    /// </summary>
    /// <param name="provider">The provider id (for example <c>openai</c>); its node id is the exception's <see cref="AdapterFailureException.NodeId"/>.</param>
    /// <param name="setupHint">The connector's corrective sentence naming the configuration key or environment variable
    /// (its <c>Constants.Adapter.SetupHint</c>). It must not contain a credential.</param>
    /// <param name="retry">The retry policy; <see cref="AiRetryOptions.Enabled"/> false sends every call once.</param>
    /// <param name="timeout">The per-call timeout, retry waits included.</param>
    public static HttpProfile Profile(string provider, string setupHint, AiRetryOptions retry, TimeSpan timeout)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentNullException.ThrowIfNull(retry);
        return new HttpProfile
        {
            Timeout = timeout,
            // Koan:Ai:Retry:MaxAttempts counts sends; the schedule counts retries after the first.
            Retry = retry.Enabled
                ? new RetrySchedule
                {
                    FirstDelay = TimeSpan.FromMilliseconds(Math.Clamp(
                        retry.BaseDelayMilliseconds,
                        AiResilienceConstants.Limits.MinBaseDelayMilliseconds,
                        AiResilienceConstants.Limits.MaxBaseDelayMilliseconds)),
                    MaxDelay = TimeSpan.FromSeconds(Math.Clamp(
                        retry.MaxDelaySeconds,
                        AiResilienceConstants.Limits.MinDelaySeconds,
                        AiResilienceConstants.Limits.MaxDelaySeconds)),
                    MaxAttempts = Math.Clamp(
                        retry.MaxAttempts, AiResilienceConstants.Limits.MinAttempts, AiResilienceConstants.Limits.MaxAttempts) - 1
                }
                : RetrySchedule.None,
            SecretHeaders = AiResilienceConstants.Headers.Credentials,
            SecretQueryKeys = AiResilienceConstants.Query.CredentialParameters,
            Failures = AiResilienceConstants.Failures.Map,
            ReadCodes = static body => AiProviderErrorDetail.Parse(body).Identifiers(),
            Fail = failure => Create(failure, provider, setupHint)
        };
    }

    /// <summary>The id of the AI node that serves <paramref name="provider"/> (<c>ai:anthropic</c>): what a failure
    /// names as <see cref="AdapterFailureException.NodeId"/>.</summary>
    public static string NodeIdOf(string provider) => $"ai:{provider}";

    /// <summary>The core kind an AI kind refines: <see cref="AdapterFailureKind.InvalidRequest"/> for each.</summary>
    public static AdapterFailureKind CoreKindOf(AiFailureKind kind) => kind switch
    {
        AiFailureKind.Refused or AiFailureKind.Blocked or AiFailureKind.Truncated => AdapterFailureKind.InvalidRequest,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
    };

    /// <summary>The meaning of an AI kind: its core kind, refined by it.</summary>
    public static FailureMeaning Meaning(AiFailureKind kind) => new(CoreKindOf(kind), kind);

    /// <summary>
    /// The layer's one check of a typed call's answer (Ai§3 Typed output): an answer that finished
    /// <see cref="AiFinishReason.Refused"/>, <see cref="AiFinishReason.Blocked"/> or <see cref="AiFinishReason.Length"/>
    /// is not the requested type, so the call fails with <see cref="AiFailureKind.Refused"/>,
    /// <see cref="AiFailureKind.Blocked"/> or <see cref="AiFailureKind.Truncated"/>, never retry-safe. No adapter
    /// throws for it. The message never carries the model's text.
    /// </summary>
    /// <param name="response">The answer to a typed call.</param>
    /// <param name="type">The type the call asked for.</param>
    public static void EnsureTypedAnswer(AiChatResponse response, Type type)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(type);

        (AiFailureKind Kind, string Message)? failure = response.Finish switch
        {
            AiFinishReason.Refused => (AiFailureKind.Refused,
                $"The model declined to answer as {type.Name}. Change the request; sending it again unchanged will not help."),
            AiFinishReason.Blocked => (AiFailureKind.Blocked,
                $"The provider's safety filter stopped the answer for {type.Name}. Change the prompt or its content."),
            AiFinishReason.Length => (AiFailureKind.Truncated,
                $"The answer for {type.Name} stopped at the output limit before it was complete. Raise ChatOptions.MaxTokens or shorten the prompt."),
            _ => null
        };

        if (failure is { } found)
        {
            throw new AdapterFailureException(
                Meaning(found.Kind), response.NativeFinish, retrySafe: false, found.Message, nodeId: NodeIdOfAnswer(response));
        }
    }

    /// <summary>
    /// Builds (does not throw) the failure for a typed call whose answer finished normally but does not read as the
    /// requested type: core's <see cref="AdapterFailureKind.InvalidResponse"/>, not a family kind.
    /// </summary>
    /// <param name="response">The answer that did not read.</param>
    /// <param name="type">The type the call asked for.</param>
    /// <param name="errors">What the reader found wrong, without the model's text.</param>
    public static AdapterFailureException Unreadable(AiChatResponse response, Type type, IEnumerable<string>? errors = null)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(type);

        var found = errors is null ? "" : string.Join("; ", errors);
        return new AdapterFailureException(
            AdapterFailureKind.InvalidResponse,
            nativeCode: null,
            retrySafe: false,
            $"The answer finished normally but does not read as {type.Name}{(found.Length > 0 ? $": {found}" : "")}. " +
            "Choose a model that follows the schema, or simplify the requested type.",
            nodeId: NodeIdOfAnswer(response));
    }

    /// <summary>
    /// Builds (does not throw) the failure for an answer that arrived as a success but is empty where content is
    /// required: no body, no embedding, no image (Ai§3 Empty answer). It is core's
    /// <see cref="AdapterFailureKind.InvalidResponse"/>, on every adapter, and never retry-safe.
    /// </summary>
    /// <param name="provider">The provider id.</param>
    /// <param name="message">What was missing, in the adapter's words.</param>
    public static AdapterFailureException Empty(string provider, string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        return new AdapterFailureException(
            AdapterFailureKind.InvalidResponse, nativeCode: null, retrySafe: false, message, nodeId: NodeIdOf(provider));
    }

    private static string? NodeIdOfAnswer(AiChatResponse response)
        => string.IsNullOrWhiteSpace(response.AdapterId) ? null : NodeIdOf(response.AdapterId);

    /// <summary>
    /// Builds (does not throw) the classified <see cref="AdapterFailureException"/> for a failed call, from the kind,
    /// status, wait, attempt count and redacted capture <see cref="AdapterHttp"/> observed.
    /// </summary>
    /// <param name="failure">The failed call.</param>
    /// <param name="provider">The provider id.</param>
    /// <param name="setupHint">The connector's corrective configuration sentence.</param>
    public static AdapterFailureException Create(HttpFailure failure, string provider, string setupHint)
    {
        ArgumentNullException.ThrowIfNull(failure);
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);

        var detail = AiProviderErrorDetail.Parse(failure.Capture);
        return Build(
            provider,
            setupHint,
            failure.Kind,
            failure.Status,
            detail,
            failure.RetryAfter ?? detail.RetryDelay,
            failure.Attempts,
            streamed: false);
    }

    /// <summary>
    /// Recognises a provider error delivered inside a successful server-sent-event stream and builds the classified
    /// exception: an event named <c>error</c> (Anthropic <c>event: error</c>), or a data payload whose root carries an
    /// <c>error</c> member (OpenAI/GLM <c>data: {"error":{...}}</c>, Gemini <c>data: {"error":{...}}</c>). Ordinary
    /// content events return false. Anthropic <c>overloaded_error</c> classifies as
    /// <see cref="AdapterFailureKind.Overloaded"/>.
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
        [NotNullWhen(true)] out AdapterFailureException? exception)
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

        exception = Build(provider, setupHint, kind, status, detail, detail.RetryDelay, attempts: 1, streamed: true);
        return true;
    }

    /// <summary>
    /// Classifies a failure by vendor code first and HTTP status second. Vendor codes that decide the kind regardless
    /// of status: <c>overloaded_error</c>/<c>UNAVAILABLE</c> (Overloaded); <c>rate_limit_error</c>/<c>rate_limit_exceeded</c>/
    /// <c>RESOURCE_EXHAUSTED</c> (RateLimited); <c>authentication_error</c>/<c>invalid_api_key</c>/<c>UNAUTHENTICATED</c>/
    /// <c>API_KEY_INVALID</c> (Unauthenticated); <c>permission_error</c>/<c>PERMISSION_DENIED</c>/<c>insufficient_quota</c>/
    /// <c>billing_error</c>/<c>credit_balance_exhausted</c> and GLM <c>1113</c>/<c>1316</c>/<c>1317</c> (Forbidden). Otherwise 401 Unauthenticated, 403 Forbidden, 404 NotFound, 429 RateLimited,
    /// 503 and 529 Overloaded, 400/409/413/415/422 InvalidRequest; any other status means what <see cref="AdapterHttp.MeaningOf"/> says (408 Timeout, 500 Transient, 502 Unreachable), and no status Unknown. Both tables are
    /// <see cref="AiResilienceConstants.Failures"/>, the same map <see cref="Profile"/> gives <see cref="AdapterHttp"/>.
    /// </summary>
    /// <param name="statusCode">The HTTP status, or null for a stream error without one.</param>
    /// <param name="vendorCode">A vendor error code, type, status, or reason; null when none.</param>
    public static AdapterFailureKind Classify(HttpStatusCode? statusCode, string? vendorCode)
        => ClassifyIdentifiers(statusCode, vendorCode is null ? Array.Empty<string>() : new[] { vendorCode });

    internal static AdapterFailureKind Classify(HttpStatusCode? statusCode, AiProviderErrorDetail detail)
        => ClassifyIdentifiers(statusCode, detail.Identifiers());

    private static AdapterFailureKind ClassifyIdentifiers(HttpStatusCode? statusCode, IEnumerable<string> identifiers)
    {
        foreach (var identifier in identifiers)
        {
            var kind = AiResilienceConstants.Failures.Map.Classify(identifier).Kind;
            if (kind != AdapterFailureKind.Unknown) return kind;
        }

        if (statusCode is not { } status)
        {
            return AdapterFailureKind.Unknown;
        }

        var declared = AiResilienceConstants.Failures.Map.Classify((int)status).Kind;
        return declared != AdapterFailureKind.Unknown ? declared : AdapterHttp.MeaningOf(status).Kind;
    }

    private static HttpStatusCode? StatusFor(AdapterFailureKind kind) => kind switch
    {
        AdapterFailureKind.Unauthenticated => HttpStatusCode.Unauthorized,
        AdapterFailureKind.Forbidden => HttpStatusCode.Forbidden,
        AdapterFailureKind.RateLimited => HttpStatusCode.TooManyRequests,
        AdapterFailureKind.Overloaded => HttpStatusCode.ServiceUnavailable,
        AdapterFailureKind.InvalidRequest => HttpStatusCode.BadRequest,
        AdapterFailureKind.NotFound => HttpStatusCode.NotFound,
        _ => null
    };

    private static AdapterFailureException Build(
        string provider,
        string setupHint,
        AdapterFailureKind kind,
        HttpStatusCode? status,
        AiProviderErrorDetail detail,
        TimeSpan? retryAfter,
        int attempts,
        bool streamed)
    {
        // A capture from AdapterHttp is already free of the request's credentials; pattern redaction runs again here
        // for stream events and for anything key-shaped.
        var limit = AiResilienceConstants.Limits.MaxProviderTextLength;
        var code = Redactor.Redact(detail.PrimaryCode, [], limit);
        var vendorMessage = Redactor.Redact(detail.Message, [], limit);
        var hint = Redactor.Redact(setupHint, [], limit);

        var meaning = streamed && kind == AdapterFailureKind.Unknown
            ? AiResilienceConstants.Messages.StreamFailure
            : kind switch
            {
                AdapterFailureKind.Unauthenticated => AiResilienceConstants.Messages.Unauthenticated,
                AdapterFailureKind.Forbidden => AiResilienceConstants.Messages.Forbidden,
                AdapterFailureKind.RateLimited => AiResilienceConstants.Messages.RateLimited,
                AdapterFailureKind.Overloaded => AiResilienceConstants.Messages.Overloaded,
                AdapterFailureKind.InvalidRequest => AiResilienceConstants.Messages.InvalidRequest,
                AdapterFailureKind.NotFound => AiResilienceConstants.Messages.NotFound,
                AdapterFailureKind.Unreachable => AiResilienceConstants.Messages.Unreachable,
                AdapterFailureKind.Timeout => AiResilienceConstants.Messages.Timeout,
                _ => AiResilienceConstants.Messages.Upstream
            };

        var message = new StringBuilder()
            .Append("AI provider '").Append(provider).Append("' ").Append(meaning)
            .Append(" (");
        message.Append(status is { } s
            ? string.Create(CultureInfo.InvariantCulture, $"HTTP {(int)s}")
            : streamed ? "stream error" : "no response");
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
            case AdapterFailureKind.Unauthenticated:
            case AdapterFailureKind.Forbidden:
                message.Append(hint ?? AiResilienceConstants.Messages.Unconfigured);
                break;
            case AdapterFailureKind.RateLimited:
            case AdapterFailureKind.Overloaded:
                message.Append(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Koan sent the request {attempts} time(s); transient retries are bounded by {AiRetryOptions.SectionPath}:MaxAttempts and MaxDelaySeconds."));
                if (retryAfter is { } wait)
                {
                    message.Append(string.Create(CultureInfo.InvariantCulture, $" The provider asked to wait {Math.Ceiling(wait.TotalSeconds):0} s."));
                }

                break;
            case AdapterFailureKind.InvalidRequest:
            case AdapterFailureKind.NotFound:
                message.Append("Check the requested model id and the provider's DefaultModel and request options.");
                break;
            case AdapterFailureKind.Unreachable:
            case AdapterFailureKind.Timeout:
                message.Append(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Koan sent the request {attempts} time(s); check the provider's BaseUrl and RequestTimeoutSeconds."));
                break;
            default:
                message.Append(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Koan sent the request {attempts} time(s); only a connection failure, 408, 429, 5xx and 529 are retried."));
                break;
        }

        // The status rides as the native code when the provider named no code of its own; every AI inference call is
        // declared RetryScope.Safe, so a transient kind is also safe to retry.
        var nativeCode = code ?? (status is { } numeric ? ((int)numeric).ToString(CultureInfo.InvariantCulture) : null);
        return new AdapterFailureException(kind, nativeCode, kind.IsTransient(), message.ToString(), retryAfter,
            nodeId: NodeIdOf(provider));
    }
}
