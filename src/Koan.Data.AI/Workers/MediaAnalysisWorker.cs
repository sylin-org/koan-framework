using Koan.Data.AI.Options;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Koan.Data.AI.Workers;

/// <summary>
/// Compatibility facade retained for callers referencing <see cref="MediaAnalysisWorker"/> directly.
/// Async media analysis now executes through <c>Koan.Jobs</c> via <see cref="MediaAnalysisJob{TEntity}"/>.
/// </summary>
[Obsolete("Async media analysis now executes through Koan.Jobs (MediaAnalysisJob<TEntity>).")]
public sealed class MediaAnalysisWorker(
    ILogger<MediaAnalysisWorker> logger,
    IOptions<MediaAnalysisOptions> options) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogDebug(
            "MediaAnalysisWorker is superseded by Koan.Jobs (MediaAnalysisJob<TEntity>); Enabled={Enabled}.",
            options.Value.Enabled);
        return Task.CompletedTask;
    }
}
