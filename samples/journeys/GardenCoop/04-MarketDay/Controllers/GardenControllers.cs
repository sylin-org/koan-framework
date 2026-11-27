using GardenCoop.Models;
using Koan.Data.Analytics.Web.Controllers;
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GardenCoop.Controllers;

[Route("api/garden/members")]
public sealed class MembersController : EntityReadController<Member>;

[Route("api/garden/plots")]
public sealed class PlotsController : EntityWriteController<Plot>;

[Route("api/garden/sensors")]
public sealed class SensorsController : EntityWriteController<Sensor>;

[Route("api/garden/reminders")]
public sealed class RemindersController : EntityWriteController<Reminder>;

[Route("api/garden/readings")]
public sealed class ReadingsController : EntityWriteController<Reading>
{
    [HttpGet("recent/{plotId}")]
    public async Task<ActionResult<IReadOnlyList<Reading>>> GetRecent(
        [FromRoute] string plotId,
        [FromQuery] int take = Reading.WindowSize,
        CancellationToken cancellationToken = default)
        => Ok(await Reading.Recent(plotId, take, cancellationToken));
}

[Route("api/garden/produce")]
public sealed class ProduceController : EntityReadController<Produce>;

[Authorize, Route("api/garden/market/posters")]
public sealed class PostersController : EntityReadController<PosterAsset>;

[Route("api/garden/analytics/readings")]
public sealed class ReadingsAnalyticsController : AnalyticsController<Reading>;
