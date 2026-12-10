using Microsoft.Extensions.DependencyInjection;
using Koan.Core.Nodes;
using Koan.AI.Catalog;
using Koan.AI.Limits;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Routing;
using Koan.AI.Web.Authorization;
using Koan.AI.Web.Options;
using Koan.Core.Hosting.App;
using Koan.Web.Controllers;

namespace Koan.AI.Web.Controllers;

[ApiController]
[Route(Constants.Routes.Base)]
[TypeFilter(typeof(AiWebAuthorizationFilter))]
[TypeFilter(typeof(AiFailureFilter))]
public sealed class AiController : ControllerBase
{
    private readonly IAiPipeline _ai;
    private readonly AdapterGraph _graph;
    private readonly AiElection _election;
    private readonly AiCallerBoundary _boundary;
    private readonly AiWebOptions _options;
    private readonly IHostEnvironment? _environment;
    private readonly ILogger<AiController>? _logger;

    public AiController(
        IAiPipeline ai,
        AdapterGraph graph,
        AiElection election,
        AiCallerBoundary boundary,
        IOptions<AiWebOptions>? options = null,
        IHostEnvironment? environment = null,
        ILogger<AiController>? logger = null)
    {
        _ai = ai;
        _graph = graph;
        _election = election;
        _boundary = boundary;
        _options = options?.Value ?? new AiWebOptions();
        _environment = environment;
        _logger = logger;
    }

    private IReadOnlyList<AiSourceSlot> Slots => AiSourceSlot.All(_graph);

    [AllowAnonymous]
    [HttpGet(Constants.Routes.Health)]
    public IActionResult Health()
    {
        var total = Slots.Count;
        var state = total > 0 ? "Ready" : "Inactive";
        var message = total > 0
            ? $"{total} AI provider adapter(s) available."
            : "The AI HTTP projection is active, but no provider adapter is available.";
        return Ok(new { state, adapters = total, message });
    }

    [HttpGet(Constants.Routes.Adapters)]
    public IActionResult Adapters()
        => Ok(Slots.Select(slot => new
        {
            slot.Provider.Id,
            slot.Provider.Name,
            slot.Provider.Type,
            Capabilities = AiCapabilities.Of(slot.Provider).OrderBy(capability => capability)
        }));

    [HttpGet(Constants.Routes.Models)]
    public async Task<IActionResult> Models(CancellationToken ct)
    {
        var results = new List<AiModelDescriptor>();
        var failures = new List<object>();
        foreach (var source in Slots)
        {
            try
            {
                var snapshot = await source.Catalog.Read(ct);
                results.AddRange(snapshot.Models);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _logger?.LogWarning(exception, "AI adapter '{AdapterId}' failed to list models.", source.Provider.Id);
                var error = KoanEnv.Gate.DevelopmentOnly(_environment)
                    ? exception.Message
                    : "Adapter model listing failed.";
                failures.Add(new
                {
                    adapterId = source.Provider.Id,
                    error
                });
            }
        }
        return Ok(new { models = results, failures });
    }

    [HttpGet(Constants.Routes.Capabilities)]
    public IActionResult Capabilities()
    {
        var caps = Slots.Select(slot => new
        {
            slot.Provider.Id,
            slot.Provider.Type,
            Capabilities = AiCapabilities.Of(slot.Provider).OrderBy(capability => capability),
            ModelManagement = slot.Provider.ModelManager is not null
        });
        return Ok(caps);
    }

    [HttpGet(Constants.Routes.Sources)]
    public IActionResult Sources()
        => Ok(BuildSourcesSnapshot());

    [AiModelManagement]
    [HttpPost(Constants.Routes.SourcesSelect)]
    public IActionResult SelectSource([FromBody] SelectAiSourceRequest? request)
    {
        if (request is null)
        {
            return new Problem(StatusCodes.Status400BadRequest, "Request body is required.").ToResult();
        }

        using var scope = HttpContext?.RequestServices is { } services ? AppHost.PushScope(services) : null;
        if (request.Reset)
        {
            Ai.Sources.Reset();
            return Ok(BuildSourcesSnapshot());
        }

        if (string.IsNullOrWhiteSpace(request.Source))
        {
            return new Problem(StatusCodes.Status400BadRequest, "Source is required when Reset is false.").ToResult();
        }

        var sourceId = request.Source.Trim();
        if (AiSourceSlot.Of(_graph, sourceId) is not { } slot)
        {
            // 404 carries no Word, so the client branches on the kind every Koan 404 answers: "absent".
            return new Problem(StatusCodes.Status404NotFound, $"AI source '{sourceId}' is not registered.").ToResult();
        }

        try
        {
            Ai.Sources.Select(sourceId, request.Capability);
            return Ok(BuildSourcesSnapshot());
        }
        catch (InvalidOperationException ex)
        {
            var correction = slot.Node.Status.Correction;
            var errors = string.IsNullOrWhiteSpace(correction)
                ? null
                : new Dictionary<string, string[]> { ["correction"] = [correction] };
            return new Problem(StatusCodes.Status409Conflict, ex.Message, Word: "unready", Errors: errors).ToResult();
        }
    }

    // The sources are the composed slots, each with its node's status; which verbs each serves is the election record.
    private object BuildSourcesSnapshot()
    {
        using var scope = HttpContext?.RequestServices is { } services ? AppHost.PushScope(services) : null;
        var selections = _election.Current.Values
            .Where(static elected => elected is { Reason: "selected", Source: not null })
            .ToDictionary(static elected => elected.Verb.ToString(), static elected => elected.Source!, StringComparer.OrdinalIgnoreCase);

        var items = Ai.Sources.All().Select(described =>
        {
            var activeFor = _election.VerbsOf(described.Id)
                .Select(static verb => verb.ToString())
                .OrderBy(static verb => verb, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            return new
            {
                id = described.Id,
                name = described.Name,
                providerFamily = described.ProviderFamily,
                transport = described.Transport,
                state = described.Status.State.ToString(),
                reason = described.Status.Reason?.ToString(),
                message = described.Status.Message,
                correction = described.Status.Correction,
                // A route is an endpoint URL: the snapshot carries each route's state, never where it points.
                routes = described.Routes.Select(static each => new { state = each.Status?.State.ToString(), reason = each.Status?.Reason?.ToString() }).ToArray(),
                version = described.Version,
                capabilities = described.Capabilities,
                baselinePriority = described.BaselinePriority,
                isSelected = selections.Values.Any(source => string.Equals(source, described.Id, StringComparison.OrdinalIgnoreCase)),
                activeFor
            };
        }).ToArray();

        var image = _election.For(AiVerb.Imagine).Source;
        return new
        {
            activeChatSource = _election.For(AiVerb.Chat).Source,
            activeEmbedSource = _election.For(AiVerb.Embed).Source,
            activeImageSource = image,
            activeImagineSource = image,
            activeGlobalSource = Ai.Sources.Active(),
            capabilitySelections = selections,
            endpoints = items
        };
    }

    public sealed record SelectAiSourceRequest(string? Source = null, string? Capability = null, bool Reset = false);

    [HttpPost(Constants.Routes.Ocr)]
    public async Task<IActionResult> Ocr(IFormFile file, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
            return BadRequest(new { message = "Image file is required." });

        var maxBytes = _options.MaxOcrFileBytes;
        if (maxBytes > 0 && file.Length > maxBytes)
            return new Problem(
                StatusCodes.Status413PayloadTooLarge,
                $"Image file exceeds maximum allowed size of {maxBytes} bytes.").ToResult();

        using var ms = new System.IO.MemoryStream();
        await file.CopyToAsync(ms, ct);
        var imageBytes = ms.ToArray();

        // AI-0050: the image is the caller's, so the prompt that carries it is too.
        using var author = Ai.AsCaller();
        var text = await Ai.Ocr(imageBytes, new Contracts.Options.OcrOptions
        {
            MimeType = file.ContentType
        }, ct);

        return Ok(new { text });
    }

    [AiModelManagement]
    [HttpPost(Constants.Routes.AdapterModelInstall)]
    public Task<IActionResult> InstallModel(string adapterId, [FromBody] AiModelOperationRequest request, CancellationToken ct)
        => ExecuteModelOperation(adapterId, request, static (manager, payload, token) => manager.EnsureInstalled(payload, token), ct);

    [AiModelManagement]
    [HttpPost(Constants.Routes.AdapterModelRefresh)]
    public Task<IActionResult> RefreshModel(string adapterId, [FromBody] AiModelOperationRequest request, CancellationToken ct)
        => ExecuteModelOperation(adapterId, request, static (manager, payload, token) => manager.Refresh(payload, token), ct);

    [AiModelManagement]
    [HttpPost(Constants.Routes.AdapterModelFlush)]
    public Task<IActionResult> FlushModel(string adapterId, [FromBody] AiModelOperationRequest request, CancellationToken ct)
        => ExecuteModelOperation(adapterId, request, static (manager, payload, token) => manager.Flush(payload, token), ct);

    [HttpPost(Constants.Routes.Chat)]
    public async Task<ActionResult<AiChatResponse>> Chat([FromBody] AiChatRequest request, CancellationToken ct)
    {
        if (!_boundary.TryAdmit(request, out var admitted, out var refusal))
        {
            return refusal!;
        }

        var res = await _ai.Prompt(FromCaller(admitted), ct);
        return Ok(res);
    }

    /// <summary>
    /// AI-0050: a request bound from HTTP is the caller's prompt, whatever its body says: the author is set here, after
    /// binding, and the body has no member that sets it.
    /// </summary>
    private static AiChatRequest FromCaller(AiChatRequest request)
        => request with { Context = (request.Context ?? new AiConversationContext()) with { Author = AiAuthor.Caller } };

    /// <summary>
    /// Streams text deltas over server-sent events. The first delta is read before the response opens, so a provider
    /// failure before the first byte answers the same Problem as <c>POST /ai/chat</c>.
    /// </summary>
    [HttpPost(Constants.Routes.ChatStream)]
    public IActionResult ChatStream([FromBody] AiChatRequest request, CancellationToken ct)
        => _boundary.TryAdmit(request, out var admitted, out var refusal)
            ? new AiPrimedStreamResult(StreamDeltas(FromCaller(admitted), ct))
            : refusal!;

    private async IAsyncEnumerable<string> StreamDeltas(
        AiChatRequest request,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var chunk in _ai.Stream(request, ct))
        {
            var payload = chunk.DeltaText;
            if (string.IsNullOrEmpty(payload))
            {
                continue;
            }

            yield return payload;
        }
    }

    [HttpPost(Constants.Routes.Embeddings)]
    public async Task<ActionResult<AiEmbeddingsResponse>> Embeddings([FromBody] AiEmbeddingsRequest request, CancellationToken ct)
    {
        if (!_boundary.TryAdmit(request, out var refusal))
        {
            return refusal!;
        }

        var res = await _ai.Embed(request, ct);
        return Ok(res);
    }

    private async Task<IActionResult> ExecuteModelOperation(
        string adapterId,
        AiModelOperationRequest request,
        Func<IAiModelManager, AiModelOperationRequest, CancellationToken, Task<AiModelOperationResult>> operation,
        CancellationToken ct)
    {
        if (request is null)
        {
            return BadRequest(new { message = "Model operation payload is required." });
        }

        if (string.IsNullOrWhiteSpace(request.Model))
        {
            return BadRequest(new { message = "Model name is required." });
        }

        var adapter = AiSourceSlot.Of(_graph, adapterId)?.Provider;
        if (adapter is null)
        {
            return NotFound(new { message = $"Adapter '{adapterId}' was not found." });
        }

        if (adapter.ModelManager is not IAiModelManager manager)
        {
            return StatusCode(StatusCodes.Status405MethodNotAllowed, new { message = $"Adapter '{adapterId}' does not support model management." });
        }

        var normalized = request with
        {
            Model = request.Model.Trim(),
            Provenance = request.Provenance ?? new AiModelProvenance
            {
                RequestedBy = "ai-api",
                Reason = "manual",
                RequestedAt = DateTimeOffset.UtcNow,
                Metadata = new Dictionary<string, string>
                {
                    ["adapter_id"] = adapter.Id,
                    ["operation"] = operation.Method.Name
                }
            }
        };

        var result = await operation(manager, normalized, ct);
        if (!result.Success)
        {
            return StatusCode(StatusCodes.Status502BadGateway, result);
        }

        return Ok(result);
    }
}
