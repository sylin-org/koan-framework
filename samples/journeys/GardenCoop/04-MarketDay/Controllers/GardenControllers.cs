using GardenCoop.Models;
using Koan.Data.Analytics.Web.Controllers;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GardenCoop.Controllers;

[Route("api/garden/members")]
public class MembersController : EntityReadController<Member>;

[Route("api/garden/plots")]
public class PlotsController : EntityWriteController<Plot>;

[Route("api/garden/sensors")]
public class SensorsController : EntityWriteController<Sensor>;

[Route("api/garden/reminders")]
public class RemindersController : EntityWriteController<Reminder>;

[Route("api/garden/readings")]
public class ReadingsController : EntityWriteController<Reading>
{
    [HttpGet("recent/{plotId}")]
    public async Task<ActionResult<IReadOnlyList<Reading>>> GetRecent(
        [FromRoute] string plotId,
        [FromQuery] int take = Reading.WindowSize,
        CancellationToken cancellationToken = default)
        => Ok(await Reading.Recent(plotId, take, cancellationToken));
}

[Route("api/garden/produce")]
public class ProduceController : EntityReadController<Produce>
{
    public record LexicalSearchHit(Produce Item, double Score, string? Snippet);

    [Authorize, HttpGet("lexical")]
    public async Task<ActionResult<IReadOnlyList<LexicalSearchHit>>> LexicalSearch(
        [FromQuery] string? q,
        [FromQuery] int topK = 10,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(q))
            return BadRequest("Search query 'q' is required.");

        var lexical = Data<Produce, string>.As<Koan.Data.Abstractions.Lexical.ILexicalSearchRepository<Produce, string>>()
            ?? throw new NotSupportedException("Produce lexical search requires a full-text capable store.");
        var matches = await lexical.Search(
            new Koan.Data.Abstractions.Lexical.LexicalQuery(
                q,
                page: 1,
                size: Math.Clamp(topK, 1, 100),
                snippet: new Koan.Data.Abstractions.Lexical.LexicalSnippet()),
            scope: null,
            ct);
        if (matches.Count == 0)
            return Ok(Array.Empty<LexicalSearchHit>());

        var items = (await Produce.Get(matches.Select(static m => m.Id), ct))
            .Where(static p => p is not null)
            .ToDictionary(static p => p!.Id, static p => p!);

        return Ok(matches
            .Where(m => items.ContainsKey(m.Id))
            .Select(m => new LexicalSearchHit(items[m.Id], m.Score, m.Snippet))
            .ToArray());
    }
}

[Authorize, Route("api/garden/market/posters")]
public class PostersController : EntityReadController<PosterAsset>;

[Route("api/garden/analytics/readings")]
public class ReadingsAnalyticsController : AnalyticsController<Reading>;
