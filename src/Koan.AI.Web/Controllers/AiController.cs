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
using Koan.AI.Contracts.Routing;
using Koan.AI.Contracts.Sources;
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
    private readonly IAiAdapterRegistry _registry;
    private readonly AiWebOptions _options;
    private readonly IHostEnvironment? _environment;
    private readonly ILogger<AiController>? _logger;
    private readonly IAiEndpointCatalog? _endpointCatalog;
    private readonly IAiSourceRegistry? _sourceRegistry;

    public AiController(
        IAiPipeline ai,
        IAiAdapterRegistry registry,
        IOptions<AiWebOptions>? options = null,
        IHostEnvironment? environment = null,
        ILogger<AiController>? logger = null,
        IAiEndpointCatalog? endpointCatalog = null,
        IAiSourceRegistry? sourceRegistry = null)
    {
        _ai = ai;
        _registry = registry;
        _options = options?.Value ?? new AiWebOptions();
        _environment = environment;
        _logger = logger;
        _endpointCatalog = endpointCatalog;
        _sourceRegistry = sourceRegistry;
    }

    [AllowAnonymous]
    [HttpGet(Constants.Routes.Health)]
    public IActionResult Health()
    {
        var total = _registry.All.Count;
        var state = total > 0 ? "Ready" : "Inactive";
        var message = total > 0
            ? $"{total} AI provider adapter(s) available."
            : "The AI HTTP projection is active, but no provider adapter is available.";
        return Ok(new { state, adapters = total, message });
    }

    [HttpGet(Constants.Routes.Adapters)]
    public IActionResult Adapters()
        => Ok(_registry.All.Select(a => new
        {
            a.Id,
            a.Name,
            a.Type,
            Capabilities = AiCapabilities.Of(a).OrderBy(capability => capability)
        }));

    [HttpGet(Constants.Routes.Models)]
    public async Task<IActionResult> Models(CancellationToken ct)
    {
        var results = new List<AiModelDescriptor>();
        var failures = new List<object>();
        var graph = HttpContext.RequestServices.GetRequiredService<AdapterGraph>();
        foreach (var a in _registry.All)
        {
            try
            {
                if (AiSourceSlot.Of(graph, a.Id) is not { } source) continue;
                var snapshot = await source.Catalog.Read(ct);
                results.AddRange(snapshot.Models);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _logger?.LogWarning(exception, "AI adapter '{AdapterId}' failed to list models.", a.Id);
                var error = KoanEnv.Gate.DevelopmentOnly(_environment)
                    ? exception.Message
                    : "Adapter model listing failed.";
                failures.Add(new
                {
                    adapterId = a.Id,
                    error
                });
            }
        }
        return Ok(new { models = results, failures });
    }

    [HttpGet(Constants.Routes.Capabilities)]
    public IActionResult Capabilities()
    {
        var caps = _registry.All.Select(a => new
        {
            a.Id,
            a.Type,
            Capabilities = AiCapabilities.Of(a).OrderBy(capability => capability),
            ModelManagement = a.ModelManager is not null
        });
        return Ok(caps);
    }

    [HttpGet(Constants.Routes.Sources)]
    public IActionResult Sources()
        => Ok(BuildSourcesSnapshot());

    [HttpPost(Constants.Routes.SourcesSelect)]
    public IActionResult SelectSource([FromBody] SelectAiSourceRequest? request)
    {
        if (request is null)
        {
            return new Problem(StatusCodes.Status400BadRequest, "Request body is required.").ToResult();
        }

        if (request.Reset)
        {
            using var resetScope = HttpContext?.RequestServices is { } resetServices
                ? AppHost.PushScope(resetServices)
                : null;
            Ai.Sources.Reset();
            return Ok(BuildSourcesSnapshot());
        }

        if (string.IsNullOrWhiteSpace(request.Source))
        {
            return new Problem(StatusCodes.Status400BadRequest, "Source is required when Reset is false.").ToResult();
        }

        var sourceId = request.Source.Trim();
        if (IsUnregistered(sourceId))
        {
            // 404 carries no Word, so the client branches on the kind every Koan 404 answers: "absent".
            return new Problem(StatusCodes.Status404NotFound, $"AI source '{sourceId}' is not registered.").ToResult();
        }

        var endpoint = _endpointCatalog?.Get(sourceId);
        if (endpoint is not null && endpoint.State != AiEndpointState.Functional)
        {
            var detail = string.IsNullOrWhiteSpace(endpoint.SetupHint)
                ? $"AI source '{endpoint.Id}' is {endpoint.State} and cannot be selected."
                : $"AI source '{endpoint.Id}' is {endpoint.State}. {endpoint.SetupHint}";
            var errors = string.IsNullOrWhiteSpace(endpoint.SetupHint)
                ? null
                : new Dictionary<string, string[]> { ["setupHint"] = [endpoint.SetupHint] };
            return new Problem(StatusCodes.Status409Conflict, detail, Word: "unready", Errors: errors).ToResult();
        }

        try
        {
            using var selectScope = HttpContext?.RequestServices is { } selectServices
                ? AppHost.PushScope(selectServices)
                : null;
            Ai.Sources.Select(sourceId, request.Capability);
            return Ok(BuildSourcesSnapshot());
        }
        catch (InvalidOperationException ex)
        {
            var errors = string.IsNullOrWhiteSpace(endpoint?.SetupHint)
                ? null
                : new Dictionary<string, string[]> { ["setupHint"] = [endpoint.SetupHint] };
            return new Problem(StatusCodes.Status409Conflict, ex.Message, Word: "unready", Errors: errors).ToResult();
        }
    }

    /// <summary>
    /// A source is registered when the endpoint catalog describes it or the source registry routes it, the same two owners
    /// the selector consults. Without either owner the controller cannot tell, so the selector decides as before.
    /// </summary>
    private bool IsUnregistered(string sourceId)
        => (_endpointCatalog is not null || _sourceRegistry is not null)
           && _endpointCatalog?.Get(sourceId) is null
           && _sourceRegistry?.HasSource(sourceId) != true;

    private object BuildSourcesSnapshot()
    {
        var endpoints = MergeEndpoints();
        var activeChatSource = ResolveActiveSourceForCapability(AiCapability.Chat);
        var activeEmbedSource = ResolveActiveSourceForCapability(AiCapability.Embed);
        var activeImageSource = ResolveActiveSourceForCapability(AiCapability.Imagine);

        var selectedGlobal = _endpointCatalog?.SelectedSourceId;
        var selectedByCapability = _endpointCatalog?.SelectedSourcesByCapability;

        var items = endpoints.Select(ep =>
        {
            var liveSource = _sourceRegistry?.GetSource(ep.Id);
            var isSelected = (!string.IsNullOrWhiteSpace(selectedGlobal) &&
                              string.Equals(selectedGlobal, ep.Id, StringComparison.OrdinalIgnoreCase)) ||
                             (selectedByCapability is not null &&
                              selectedByCapability.Values.Any(v => string.Equals(v, ep.Id, StringComparison.OrdinalIgnoreCase)));

            var activeFor = ep.Capabilities
                .Where(cap => string.Equals(ResolveActiveSourceForCapability(cap), ep.Id, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(static c => c, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            return new
            {
                id = ep.Id,
                name = ep.Name,
                providerFamily = ep.ProviderFamily,
                transport = ep.Transport,
                state = ep.State.ToString(),
                version = ep.Version,
                capabilities = ep.Capabilities,
                baselinePriority = ep.BaselinePriority,
                priority = liveSource?.Priority ?? ep.BaselinePriority,
                isSelected,
                activeFor,
                setupHint = ep.SetupHint,
                detail = ep.Detail
            };
        }).ToArray();

        return new
        {
            activeChatSource,
            activeEmbedSource,
            activeImageSource,
            activeImagineSource = activeImageSource,
            activeGlobalSource = selectedGlobal,
            capabilitySelections = selectedByCapability ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
            endpoints = items
        };
    }

    private IReadOnlyList<AiEndpointDescriptor> MergeEndpoints()
    {
        if (_endpointCatalog is null && _sourceRegistry is null)
        {
            return Ai.Sources.All();
        }

        var byId = new Dictionary<string, AiEndpointDescriptor>(StringComparer.OrdinalIgnoreCase);
        if (_endpointCatalog is not null)
        {
            foreach (var endpoint in _endpointCatalog.GetAll())
            {
                byId[endpoint.Id] = endpoint;
            }
        }

        if (_sourceRegistry is not null)
        {
            foreach (var source in _sourceRegistry.GetAllSources())
            {
                if (byId.ContainsKey(source.Name))
                {
                    continue;
                }

                var adapter = _registry.Get(source.Provider);
                var caps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var cap in source.Capabilities.Keys)
                {
                    caps.Add(NormalizeCapability(cap));
                }
                foreach (var member in source.Members)
                {
                    if (member.Capabilities is null) continue;
                    foreach (var cap in member.Capabilities.Keys)
                    {
                        caps.Add(NormalizeCapability(cap));
                    }
                }
                if (adapter is not null)
                {
                    foreach (var cap in AiCapabilities.Of(adapter))
                    {
                        caps.Add(NormalizeCapability(cap));
                    }
                }

                byId[source.Name] = new AiEndpointDescriptor(
                    Id: source.Name,
                    Name: source.Name,
                    ProviderFamily: source.Provider,
                    Transport: source.Provider.EndsWith("-cli", StringComparison.OrdinalIgnoreCase)
                        ? "cli"
                        : source.Provider.Equals("inmemory-ai", StringComparison.OrdinalIgnoreCase)
                            ? "inmemory"
                            : source.Provider.Equals("onnx", StringComparison.OrdinalIgnoreCase)
                                ? "local-onnx"
                                : "http",
                    State: source.IsEnabled ? AiEndpointState.Functional : AiEndpointState.Unavailable,
                    Version: null,
                    Capabilities: caps.OrderBy(static c => c, StringComparer.OrdinalIgnoreCase).ToArray(),
                    BaselinePriority: source.Priority);
            }
        }

        return byId.Values
            .OrderByDescending(static e => e.BaselinePriority)
            .ThenBy(static e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private string? ResolveActiveSourceForCapability(string capability)
    {
        var explicitSelected = _endpointCatalog?.GetSelectedSource(capability);
        if (!string.IsNullOrWhiteSpace(explicitSelected))
        {
            var selectedSource = _sourceRegistry?.GetSource(explicitSelected);
            if (selectedSource is null || selectedSource.IsEnabled)
            {
                return explicitSelected;
            }
        }

        var globalSelected = _endpointCatalog?.SelectedSourceId;
        if (!string.IsNullOrWhiteSpace(globalSelected) && _sourceRegistry is not null)
        {
            var globalSource = _sourceRegistry.GetSource(globalSelected);
            if (globalSource is not null && globalSource.IsEnabled && SourceSupportsCapability(globalSource, capability))
            {
                return globalSource.Name;
            }
        }

        if (_sourceRegistry is not null)
        {
            var elected = _sourceRegistry.GetAllSources()
                .Where(s => s.IsEnabled && SourceSupportsCapability(s, capability))
                .OrderByDescending(static s => s.Priority)
                .ThenBy(static s => s.Name, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();

            if (elected is not null)
            {
                return elected.Name;
            }
        }

        var adapterFallback = _registry.All
            .FirstOrDefault(a => AiCapabilities.Has(a, capability) ||
                                 (capability.Equals("Embedding", StringComparison.OrdinalIgnoreCase) && AiCapabilities.Has(a, AiCapability.Embed)));
        return adapterFallback?.Id;
    }

    private bool SourceSupportsCapability(AiSourceDefinition source, string capability)
    {
        var normalized = AiCapabilityAliases.Normalize(capability);
        var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { capability, normalized };
        if (normalized.Equals("Embedding", StringComparison.OrdinalIgnoreCase))
        {
            aliases.Add(AiCapability.Embed);
        }

        foreach (var alias in aliases)
        {
            if (source.Capabilities.ContainsKey(alias))
            {
                return true;
            }

            if (source.Members.Any(m => source.GetEffectiveCapabilities(m).ContainsKey(alias)))
            {
                return true;
            }
        }

        var adapter = _registry.Get(source.Provider);
        if (adapter is not null && aliases.Any(AiCapabilities.Of(adapter).Contains))
        {
            return true;
        }

        return false;
    }

    private static string NormalizeCapability(string capability)
        => capability.Equals("Embedding", StringComparison.OrdinalIgnoreCase)
            ? AiCapability.Embed
            : capability;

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
        var res = await _ai.Prompt(request, ct);
        return Ok(res);
    }

    /// <summary>
    /// Streams text deltas over server-sent events. The first delta is read before the response opens, so a provider
    /// failure before the first byte answers the same Problem as <c>POST /ai/chat</c>.
    /// </summary>
    [HttpPost(Constants.Routes.ChatStream)]
    public IActionResult ChatStream([FromBody] AiChatRequest request, CancellationToken ct)
        => new AiPrimedStreamResult(StreamDeltas(request, ct));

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

        var adapter = _registry.Get(adapterId);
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
