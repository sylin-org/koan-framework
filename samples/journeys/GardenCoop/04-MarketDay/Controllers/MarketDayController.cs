using GardenCoop.Models;
using Koan.AI;
using Koan.Data.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GardenCoop.Controllers;

[ApiController]
[Authorize]
[Route("api/garden/market")]
public sealed class MarketDayController : ControllerBase
{
    public sealed record StewardPromptRequest(string Prompt);
    public sealed record StewardResponse(string Answer, AiReceipt Receipt);

    [HttpPost("prepare/{produceId}")]
    public async Task<ActionResult<AiTraced<HarvestPackage>>> PrepareListing(
        [FromRoute] string produceId,
        CancellationToken ct = default)
    {
        var produce = await Produce.Get(produceId, ct);
        if (produce is null)
        {
            return NotFound($"Produce '{produceId}' was not found in this co-op.");
        }

        var traced = await AiPlaybook.RunTraced(token => HarvestListingStudio.Run(produce, token), ct);
        return Ok(traced);
    }

    [HttpPost("steward")]
    public async Task<ActionResult<StewardResponse>> AskSteward(
        [FromBody] StewardPromptRequest request,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request?.Prompt))
        {
            return BadRequest("Prompt is required.");
        }

        var traced = await GardenSteward.AskTraced(request.Prompt, User, ct);
        return Ok(new StewardResponse(traced.Value, traced.Receipt));
    }
}
