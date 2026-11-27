using DevPortal.Models;
using Koan.Data.Abstractions;
using Koan.Data.Core;
using Microsoft.AspNetCore.Mvc;

namespace DevPortal.Controllers;

[ApiController]
[Route("api/publication")]
public sealed class PublicationController(ILogger<PublicationController> logger) : ControllerBase
{
    [HttpPost("reset")]
    public async Task<IActionResult> Reset(CancellationToken ct)
    {
        using (EntityContext.Source(PublicationChannel.Preview.ToString()))
            await Article.RemoveAll(RemoveStrategy.Safe, ct);

        await Article.RemoveAll(RemoveStrategy.Safe, ct);

        Article[] articles =
        [
            new() { Id = "article-composition", Title = "Composition that explains itself", Summary = "How references, startup decisions, and facts describe one runtime." },
            new() { Id = "article-entities", Title = "Business-first entities", Summary = "Keep persistence, APIs, and capability growth centered on readable domain code." },
            new() { Id = "article-draft", Title = "A draft that is not ready", Summary = "Publication policy should leave unfinished work in the editorial store." }
        ];

        await articles.Save(ct);
        await articles[0].Approve(ct);
        await articles[1].Approve(ct);

        var approvedIds = articles.Where(a => a.Status == ArticleStatus.Approved).Select(a => a.Id).Order(StringComparer.Ordinal).ToArray();
        return Ok(new { total = articles.Length, approved = approvedIds.Length, drafts = articles.Length - approvedIds.Length, approvedIds });
    }

    [HttpPost("{channel}")]
    public Task<IActionResult> Publish(PublicationChannel channel, CancellationToken ct) =>
        RunChannel(channel, "could not accept this publication", async () =>
        {
            var result = await Article.PublishApproved(channel, ct);
            var snapshot = await ReadChannel(channel, ct);
            return new { channel, result.ReadCount, result.CopiedCount, result.Duration, result.Warnings, articles = snapshot };
        }, ct);

    [HttpGet("{channel}")]
    public Task<IActionResult> Get(PublicationChannel channel, CancellationToken ct) =>
        RunChannel(channel, "is unavailable", () => ReadChannel(channel, ct), ct);

    private async Task<IActionResult> RunChannel(
        PublicationChannel channel, string statusPhrase, Func<Task<object>> operation, CancellationToken ct)
    {
        try
        {
            return Ok(await operation());
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Publication channel {Channel} failed ({Status})", channel, statusPhrase);
            var detail = channel switch
            {
                PublicationChannel.Documents => "Start the sample Mongo service with docker compose -f docker/compose.yml up -d mongo, then retry.",
                PublicationChannel.Relational => "Start the sample Postgres service with docker compose -f docker/compose.yml up -d postgres, then retry.",
                _ => "Ensure the sample directory is writable and inspect /.well-known/Koan/facts for the selected source."
            };
            return Problem(title: $"The {channel} channel {statusPhrase}.", detail: detail, statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static async Task<object> ReadChannel(PublicationChannel channel, CancellationToken ct)
    {
        using var scope = EntityContext.Source(channel.ToString());
        var articles = await Article.All(ct);
        var capabilities = Data<Article, string>.Capabilities.All.Select(c => c.Id).Order(StringComparer.Ordinal).ToArray();
        return new
        {
            channel,
            count = articles.Count,
            ids = articles.Select(a => a.Id).Order(StringComparer.Ordinal).ToArray(),
            articles,
            capabilities
        };
    }
}
