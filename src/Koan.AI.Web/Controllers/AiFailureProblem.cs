using Koan.Core.Failures;
using System.Globalization;
using Koan.AI.Resilience;
using Koan.AI.Routing;
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Koan.AI.Web.Controllers;

/// <summary>
/// The one mapping from a hosted provider's <see cref="AdapterFailureException"/> to the Problem the AI HTTP projection
/// answers: upstream Unauthenticated/Forbidden become 502 (the caller did nothing wrong, the server is misconfigured),
/// RateLimited 429 with <c>Retry-After</c>, Overloaded 503 with <c>Retry-After</c> when known, InvalidRequest 400, and
/// anything else 502. The exception's corrective message and the provider id/code appear only where
/// <see cref="KoanEnv.Gate.DevelopmentOnly"/> allows; elsewhere a generic sentence. No credential or upstream body is
/// ever written: the exception never carries either.
/// </summary>
internal static class AiFailureProblem
{
    /// <summary>The provider failure inside <paramref name="exception"/> (itself, an inner exception, or an aggregate
    /// member), or null when it is not one.</summary>
    public static AdapterFailureException? Find(Exception? exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is AdapterFailureException failure)
            {
                return failure;
            }

            if (current is AggregateException aggregate)
            {
                foreach (var inner in aggregate.Flatten().InnerExceptions)
                {
                    if (Find(inner) is { } nested)
                    {
                        return nested;
                    }
                }

                return null;
            }
        }

        return null;
    }

    /// <summary>The reach refusal inside <paramref name="exception"/> (itself or an inner exception), or null.</summary>
    public static AiReachRefusedException? FindRefusal(Exception? exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is AiReachRefusedException refusal) return refusal;
        }

        return null;
    }

    /// <summary>
    /// AI-0050: a caller's prompt the router would not send to a source that can act on its host is 403 in every
    /// environment, with the refusal's sentence: it names a setting and a source, never a credential or the prompt.
    /// </summary>
    public static IActionResult ToResult(AiReachRefusedException refusal)
    {
        ArgumentNullException.ThrowIfNull(refusal);
        return new Problem(
            StatusCodes.Status403Forbidden,
            refusal.Message,
            Word: Constants.ReachProblem.Word,
            Errors: new Dictionary<string, string[]> { [Constants.ReachProblem.Source] = [refusal.SourceId] }).ToResult();
    }

    /// <summary>
    /// Writes the <c>Retry-After</c> header (when one applies) onto <paramref name="httpContext"/>'s response and
    /// returns the Problem result for <paramref name="failure"/>.
    /// </summary>
    public static IActionResult ToResult(AdapterFailureException failure, HttpContext httpContext, IHostEnvironment? environment)
    {
        ArgumentNullException.ThrowIfNull(failure);
        ArgumentNullException.ThrowIfNull(httpContext);

        var (status, word, generic) = failure.Kind switch
        {
            AdapterFailureKind.Unauthenticated => (StatusCodes.Status502BadGateway, Constants.ProviderProblemWords.Unauthenticated, Constants.ProviderProblemMessages.Misconfigured),
            AdapterFailureKind.Forbidden => (StatusCodes.Status502BadGateway, Constants.ProviderProblemWords.Forbidden, Constants.ProviderProblemMessages.Misconfigured),
            AdapterFailureKind.RateLimited => (StatusCodes.Status429TooManyRequests, Constants.ProviderProblemWords.RateLimited, Constants.ProviderProblemMessages.RateLimited),
            AdapterFailureKind.Overloaded => (StatusCodes.Status503ServiceUnavailable, Constants.ProviderProblemWords.Overloaded, Constants.ProviderProblemMessages.Overloaded),
            AdapterFailureKind.InvalidRequest => (StatusCodes.Status400BadRequest, Constants.ProviderProblemWords.InvalidRequest, Constants.ProviderProblemMessages.InvalidRequest),
            AdapterFailureKind.NotFound => (StatusCodes.Status502BadGateway, Constants.ProviderProblemWords.NotFound, Constants.ProviderProblemMessages.Failed),
            _ => (StatusCodes.Status502BadGateway, Constants.ProviderProblemWords.Failed, Constants.ProviderProblemMessages.Failed)
        };

        var retryAfter = ResolveRetryAfterSeconds(failure, httpContext);
        if (retryAfter is { } seconds)
        {
            httpContext.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        }

        var corrective = KoanEnv.Gate.DevelopmentOnly(environment);
        var errors = corrective ? BuildErrors(failure) : null;
        return new Problem(status, corrective ? failure.Message : generic, Word: word, Errors: errors).ToResult();
    }

    private static long? ResolveRetryAfterSeconds(AdapterFailureException failure, HttpContext httpContext)
    {
        if (failure.RetryAfter is { } known)
        {
            return (long)Math.Ceiling(known.TotalSeconds);
        }

        if (failure.Kind != AdapterFailureKind.RateLimited)
        {
            return null;
        }

        // A 429 always tells the caller when to come back: without a provider hint, the configured longest single
        // retry wait (Koan:Ai:Retry:MaxDelaySeconds) is the honest upper bound this server itself would wait.
        var fallback = httpContext.RequestServices?.GetService<IOptions<AiRetryOptions>>()?.Value.MaxDelaySeconds
            ?? new AiRetryOptions().MaxDelaySeconds;
        return fallback > 0 ? fallback : null;
    }

    private static Dictionary<string, string[]> BuildErrors(AdapterFailureException failure)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(failure.NodeId))
        {
            errors[Constants.ProviderProblemErrors.Node] = [failure.NodeId];
        }

        if (!string.IsNullOrWhiteSpace(failure.NativeCode))
        {
            errors[Constants.ProviderProblemErrors.ProviderCode] = [failure.NativeCode];
        }

        return errors;
    }
}
