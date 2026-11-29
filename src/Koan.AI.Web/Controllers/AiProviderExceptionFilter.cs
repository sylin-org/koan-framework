using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Koan.AI.Web.Controllers;

/// <summary>
/// Maps a hosted provider failure (<see cref="Koan.AI.Resilience.AiProviderException"/>) thrown by an
/// <see cref="AiController"/> action, such as <c>POST /ai/chat</c> and <c>POST /ai/embeddings</c>, to the Problem
/// <see cref="AiProviderProblem"/> defines. Every other exception passes through unchanged. The pre-first-byte failure
/// of <c>POST /ai/chat/stream</c> happens during result execution, which exception filters do not observe, and is
/// mapped by <see cref="AiPrimedStreamResult"/> through the same <see cref="AiProviderProblem"/>.
/// </summary>
internal sealed class AiProviderExceptionFilter(
    IHostEnvironment environment,
    ILogger<AiProviderExceptionFilter> logger) : IExceptionFilter
{
    private readonly IHostEnvironment _environment = environment ?? throw new ArgumentNullException(nameof(environment));
    private readonly ILogger<AiProviderExceptionFilter> _logger = logger ?? throw new ArgumentNullException(nameof(logger));

    public void OnException(ExceptionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.ExceptionHandled || AiProviderProblem.Find(context.Exception) is not { } failure)
        {
            return;
        }

        // The message is the exception's sanitized corrective text; it never carries a credential or upstream body.
        _logger.LogWarning(
            "AI provider '{Provider}' failed as {Kind} (HTTP {Status}) after {Attempts} attempt(s): {Message}",
            failure.Provider,
            failure.Kind,
            (int?)failure.StatusCode,
            failure.Attempts,
            failure.Message);

        context.Result = AiProviderProblem.ToResult(failure, context.HttpContext, _environment);
        context.ExceptionHandled = true;
    }
}
