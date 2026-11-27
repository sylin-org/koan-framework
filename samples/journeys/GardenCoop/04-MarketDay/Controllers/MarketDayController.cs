using GardenCoop.Models;
using Koan.AI;
using Koan.AI.Web;
using Koan.Data.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace GardenCoop.Controllers;

[ApiController]
[Authorize]
[Route("api/garden/market")]
public sealed class MarketDayController : ControllerBase
{
    public sealed record StewardPromptRequest(string Prompt, string? SessionId = null);
    public sealed record StewardResponse(string Answer, AiReceipt Receipt, string? SessionId = null);
    public sealed record CommunePosterRequest(string CommuneName, string Tagline, string VisualTheme);
    public sealed record CommunePosterResponse(string PosterId, string Title, AiReceipt Receipt);

    [HttpPost("commune-poster")]
    public async Task<ActionResult<CommunePosterResponse>> CreateCommunePoster(
        [FromBody] CommunePosterRequest? request,
        CancellationToken ct = default)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.CommuneName) || string.IsNullOrWhiteSpace(request.VisualTheme))
            return BadRequest("CommuneName and VisualTheme are required.");

        var idea = new CommunePosterIdea(
            request.CommuneName.Trim(),
            string.IsNullOrWhiteSpace(request.Tagline) ? "Market Day" : request.Tagline.Trim(),
            request.VisualTheme.Trim());
        var title = $"{idea.CommuneName} — {idea.Tagline}";

        try
        {
            var traced = await Ai.Traced(() => CommunePoster.Render(idea, ct).SaveTo(new PosterAsset
            {
                Name = $"commune-{Guid.CreateVersion7():N}.png",
                Title = title,
                Kind = "commune"
            }, ct));
            return Ok(new CommunePosterResponse(traced.Value.Id, title, traced.Receipt));
        }
        catch (InvalidOperationException ex)
        {
            return AiUnavailable("Imagine", ex);
        }
    }

    [HttpPost("prepare/{produceId}")]
    public async Task<ActionResult<AiTraced<HarvestPackage>>> PrepareListing([FromRoute] string produceId, CancellationToken ct = default)
    {
        if (await Produce.Get(produceId, ct) is not { } produce)
            return NotFound($"Produce '{produceId}' was not found in this co-op.");

        try
        {
            return Ok(await AiPlaybook.RunTraced(token => HarvestListingStudio.Run(produce, token), ct));
        }
        catch (InvalidOperationException ex)
        {
            return AiUnavailable("generative", ex);
        }
    }

    [HttpGet("prepare/{produceId}/stream")]
    public async Task<IActionResult> PrepareListingStream([FromRoute] string produceId, CancellationToken ct = default)
        => await Produce.Get(produceId, ct) is { } produce
            ? this.StreamAiTrace(token => HarvestListingStudio.Run(produce, token), ct)
            : NotFound($"Produce '{produceId}' was not found in this co-op.");

    [HttpPost("steward")]
    public async Task<ActionResult<StewardResponse>> AskSteward([FromBody] StewardPromptRequest? request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request?.Prompt))
            return BadRequest("Prompt is required.");

        try
        {
            var sessionId = string.IsNullOrWhiteSpace(request.SessionId) ? null : request.SessionId.Trim();
            var traced = sessionId is null
                ? await GardenSteward.AskTraced(request.Prompt, User, ct)
                : await GardenSteward.InSession(sessionId).AskTraced(request.Prompt, User, ct);
            return Ok(new StewardResponse(traced.Value, traced.Receipt, sessionId));
        }
        catch (InvalidOperationException ex)
        {
            return AiUnavailable("chat/tool", ex);
        }
    }

    private ObjectResult AiUnavailable(string capability, InvalidOperationException ex)
        => StatusCode(StatusCodes.Status503ServiceUnavailable, new ProblemDetails
        {
            Status = StatusCodes.Status503ServiceUnavailable,
            Title = $"No {capability} AI runtime is active yet",
            Detail = $"{ex.Message} Configure an API key, sign in to Claude/Codex/Agy CLI, or start Ollama / ComfyUI and retry."
        });
}
