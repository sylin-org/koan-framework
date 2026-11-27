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

    [HttpGet("posters")]
    public async Task<ActionResult<IReadOnlyList<PosterAsset>>> GetPosters(CancellationToken ct = default)
    {
        var posters = await PosterAsset.All(ct);
        var ordered = posters
            .OrderByDescending(static p => p.CreatedAt)
            .ToArray();
        return Ok(ordered);
    }

    [HttpPost("commune-poster")]
    public async Task<ActionResult<CommunePosterResponse>> CreateCommunePoster(
        [FromBody] CommunePosterRequest? request,
        CancellationToken ct = default)
    {
        if (request is null ||
            string.IsNullOrWhiteSpace(request.CommuneName) ||
            string.IsNullOrWhiteSpace(request.VisualTheme))
        {
            return BadRequest("CommuneName and VisualTheme are required.");
        }

        var idea = new CommunePosterIdea(
            request.CommuneName.Trim(),
            string.IsNullOrWhiteSpace(request.Tagline) ? "Market Day" : request.Tagline.Trim(),
            request.VisualTheme.Trim());

        var title = $"{idea.CommuneName} — {idea.Tagline}";
        var slug = new string(idea.CommuneName
            .ToLowerInvariant()
            .Select(ch => char.IsLetterOrDigit(ch) ? ch : '-')
            .ToArray())
            .Trim('-');
        if (string.IsNullOrWhiteSpace(slug))
        {
            slug = "commune";
        }

        try
        {
            var traced = await Ai.Traced(() => CommunePoster.Render(idea, ct).SaveTo(new PosterAsset
            {
                Name = $"{slug}-{Guid.NewGuid().ToString("N")[..8]}.png",
                Title = title,
                Kind = "commune"
            }, ct));

            return Ok(new CommunePosterResponse(traced.Value.Id, title, traced.Receipt));
        }
        catch (InvalidOperationException ex)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new ProblemDetails
            {
                Status = StatusCodes.Status503ServiceUnavailable,
                Title = "No image generation (Imagine) AI runtime is active yet",
                Detail = $"{ex.Message} Set GEMINI_API_KEY (Nano Banana image generation), OPENAI_API_KEY (gpt-image-1), or start local ComfyUI and retry."
            });
        }
    }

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

        try
        {
            var traced = await AiPlaybook.RunTraced(token => HarvestListingStudio.Run(produce, token), ct);
            return Ok(traced);
        }
        catch (InvalidOperationException ex)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new ProblemDetails
            {
                Status = StatusCodes.Status503ServiceUnavailable,
                Title = "No generative AI runtime is active yet",
                Detail = $"{ex.Message} Set GEMINI_API_KEY (includes Nano Banana poster generation), OPENAI_API_KEY, ANTHROPIC_API_KEY, sign in to Claude/Codex/Gemini CLI, or start local Ollama / ComfyUI and retry."
            });
        }
    }

    [HttpGet("prepare/{produceId}/stream")]
    public async Task<IActionResult> PrepareListingStream(
        [FromRoute] string produceId,
        CancellationToken ct = default)
    {
        var produce = await Produce.Get(produceId, ct);
        if (produce is null)
        {
            return NotFound($"Produce '{produceId}' was not found in this co-op.");
        }

        return this.StreamAiTrace(token => HarvestListingStudio.Run(produce, token), ct);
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
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new ProblemDetails
            {
                Status = StatusCodes.Status503ServiceUnavailable,
                Title = "No chat/tool AI runtime is active yet",
                Detail = $"{ex.Message} Set GEMINI_API_KEY, OPENAI_API_KEY, ANTHROPIC_API_KEY, sign in to Claude/Codex/Gemini CLI, or start local Ollama and retry."
            });
        }
    }
}
