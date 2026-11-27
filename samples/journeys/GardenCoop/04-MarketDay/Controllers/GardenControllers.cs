using GardenCoop.Models;
using Koan.Data.Analytics.Web.Controllers;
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
public class ProduceController : EntityReadController<Produce>;

[Authorize, Route("api/garden/market/posters")]
public class PostersController : EntityReadController<PosterAsset>;

[Route("api/garden/analytics/readings")]
public class ReadingsAnalyticsController : AnalyticsController<Reading>;
