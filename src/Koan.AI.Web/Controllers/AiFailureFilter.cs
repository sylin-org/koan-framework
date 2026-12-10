using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Koan.AI.Web.Controllers;

/// <summary>
/// Maps a hosted provider failure (<see cref="Koan.Core.Failures.AdapterFailureException"/>) thrown by an
/// <see cref="AiController"/> action, such as <c>POST /ai/chat</c> and <c>POST /ai/embeddings</c>, to the Problem
/// <see cref="AiFailureProblem"/> defines. Every other exception passes through unchanged. The pre-first-byte failure
/// of <c>POST /ai/chat/stream</c> happens during result execution, which exception filters do not observe, and is
/// mapped by <see cref="AiPrimedStreamResult"/> through the same <see cref="AiFailureProblem"/>.
/// </summary>
internal sealed class AiFailureFilter(
    IHostEnvironment environment,
    ILogger<AiFailureFilter> logger) : IExceptionFilter
{
    private readonly IHostEnvironment _environment = environment ?? throw new ArgumentNullException(nameof(environment));
    private readonly ILogger<AiFailureFilter> _logger = logger ?? throw new ArgumentNullException(nameof(logger));

    public void OnException(ExceptionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!context.ExceptionHandled && AiFailureProblem.FindRefusal(context.Exception) is { } refusal)
        {
            _logger.LogInformation("A caller's AI prompt was not sent to '{Source}': {Message}", refusal.SourceId, refusal.Message);
            context.Result = AiFailureProblem.ToResult(refusal);
            context.ExceptionHandled = true;
            return;
        }

        if (context.ExceptionHandled || AiFailureProblem.Find(context.Exception) is not { } failure)
        {
            return;
        }

        // The message is the exception's sanitized corrective text; it never carries a credential or upstream body.
        _logger.LogWarning(
            "AI node '{Node}' failed as {Kind} ({NativeCode}): {Message}",
            failure.NodeId,
            failure.Kind,
            failure.NativeCode,
            failure.Message);

        context.Result = AiFailureProblem.ToResult(failure, context.HttpContext, _environment);
        context.ExceptionHandled = true;
    }
}
