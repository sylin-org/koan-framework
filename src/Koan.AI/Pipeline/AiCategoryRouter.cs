using System;
using System.Collections.Generic;
using System.Linq;
using Koan.AI.Catalog;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Categories;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;
using Koan.AI.Context;
using Koan.AI.Contracts;
using Koan.AI.Initialization;
using Koan.AI.Resolution;
using Koan.AI.Routing;
using Koan.Core.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Koan.AI.Pipeline;

/// <summary>
/// Category-aware routing engine. Resolves the source and its adapter per AI category: the scoped source, else the
/// source the election record names for the category's verb; a verb whose record names none fails with the record's
/// reason. The source is a composed slot; the request goes to the slot's serving server. For task categories (e.g. Ocr) with a
/// Via delegation, falls back to the protocol category when no source carries the task's own interface.
/// </summary>
internal sealed class AiCategoryRouter
{
    private readonly AdapterGraph _graph;
    private readonly AiElection _election;
    private readonly AiOptions _options;
    private readonly IAiRecipeProvider? _recipe;
    private readonly IAiModelAdvisor? _advisor;
    private readonly ILogger<AiCategoryRouter>? _logger;

    private static readonly IReadOnlyDictionary<string, AiCategoryDefinition> Categories =
        new Dictionary<string, AiCategoryDefinition>(StringComparer.OrdinalIgnoreCase)
        {
            [AiCapability.Chat] = new()
            {
                Name = AiCapability.Chat,
                AdapterInterface = typeof(IChat),
            },
            [AiCapability.Embed] = new()
            {
                Name = AiCapability.Embed,
                AdapterInterface = typeof(IEmbed),
            },
            [AiCapability.Ocr] = new()
            {
                Name = AiCapability.Ocr,
                AdapterInterface = typeof(IOcr),
                Via = AiCapability.Chat,
                DefaultModel = "glm-ocr",
            },
        };

    public AiCategoryRouter(
        AdapterGraph graph,
        AiElection election,
        IOptions<AiOptions> options,
        IAiRecipeProvider? recipe = null,
        IAiModelAdvisor? advisor = null,
        ILogger<AiCategoryRouter>? logger = null)
    {
        _graph = graph;
        _election = election;
        _options = options.Value;
        _recipe = recipe;
        _advisor = advisor;
        _logger = logger;
    }

    /// <summary>
    /// Resolve routing for a specific category. Merges scope overrides with config defaults. For a prompt a remote
    /// caller wrote (<paramref name="author"/>), a source that can act on its host and has not consented is never chosen
    /// (AI-0050): a source the hint or scope names is refused, and an elected one gives way to the verb's record for
    /// callers, or is refused naming the setting when no source takes the prompt.
    /// </summary>
    public AiRouteResolution Resolve(
        string category,
        string? sourceHint = null,
        string? modelHint = null,
        AiAuthor author = AiAuthor.Application)
    {
        if (!Categories.TryGetValue(category, out var definition))
            throw new InvalidOperationException($"Unknown AI category: '{category}'");

        // Merge scope context
        var (scopeSource, scopeModel) = AiCategoryScope.ResolveMerged(category, sourceHint, modelHint);
        var verb = ProtocolAdapterResolver.Verb(category);

        // The scoped source, else the election record's (configuration and runtime selection are folded into it).
        var elected = _election.For(verb);
        var effectiveSource = scopeSource ?? elected.Source;

        // Recipe layer: human-curated bindings sit between scope and advisor (AI-0032)
        var categoryOptions = GetCategoryOptions(category);
        var recipeModel = scopeModel is null ? _recipe?.GetModel(category) : null;
        var advisorModel = scopeModel is null && recipeModel is null
            ? _advisor?.GetRecommendedModel(category) : null;
        var effectiveModel = scopeModel ?? recipeModel ?? advisorModel
            ?? categoryOptions?.Model ?? definition.DefaultModel;

        if (recipeModel is not null)
            _logger?.LogDebug("Category {Category} using recipe-bound model: {Model}", category, recipeModel);
        else if (advisorModel is not null)
            _logger?.LogDebug("Category {Category} using advisor-recommended model: {Model}", category, advisorModel);

        // Via delegation: if task category and no dedicated adapter, delegate to protocol category
        var via = categoryOptions?.Via ?? definition.Via;
        if (via is not null && !HasDedicatedAdapter(definition.AdapterInterface))
        {
            _logger?.LogDebug(
                "Category {Category} delegating via {Via} (no dedicated adapter)",
                category, via);
            return Resolve(via, scopeSource, effectiveModel, author);
        }

        if (string.IsNullOrWhiteSpace(effectiveSource)) throw ProtocolAdapterResolver.NoSource(elected);

        var slot = ResolveSource(effectiveSource.Trim(), verb);
        if (author == AiAuthor.Caller && !AiCallerReach.Serves(slot.Profile))
        {
            if (scopeSource is not null) throw AiCallerReach.Named(slot.Provider, verb);
            slot = CallerSource(verb, slot);
        }

        var model = AiModelCatalog.Resolve(slot.Provider, verb, effectiveModel);

        return new AiRouteResolution(slot.Provider.Id, slot.Provider, slot, null, category, model, effectiveModel);
    }

    /// <summary>
    /// Resolve specifically for chat requests (convenience for pipeline use).
    /// </summary>
    public AiRouteResolution ResolveChat(AiChatRequest request)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));
        var author = AiAuthorScope.Of(request);

        // AI-0035/AI-0050: the in-process URL pin bypasses source resolution. The caller owns health and capability
        // tracking for ad-hoc targets; Koan acts as the HTTP+JSON executor. A caller's prompt pinned to a host agent is
        // refused like any other route that names one.
        if (request.UrlRoute is { } pin)
        {
            var pinned = SynthesizeOverrideResolution(
                url: pin.Url,
                provider: pin.Provider,
                category: AiCapability.Chat,
                model: request.Model);
            if (author == AiAuthor.Caller && !AiCallerReach.Serves(pinned.Adapter.Ai))
                throw AiCallerReach.Named(pinned.Adapter, AiVerb.Chat);
            return pinned;
        }

        var modelHint = request.Model;
        var hasImage = request.Messages?.Any(m =>
            m.Parts?.Any(p => string.Equals(p.Type, "image", StringComparison.OrdinalIgnoreCase)) == true) == true;

        // Vision-aware routing: when request contains image content and no explicit model,
        // ask the advisor for a vision-capable model instead of a text-only chat model.
        if (string.IsNullOrEmpty(modelHint) && _advisor is not null && hasImage)
        {
            var visionModel = _advisor.GetRecommendedModel(AiCapability.Vision);
            if (visionModel is not null)
            {
                _logger?.LogDebug("Vision content detected — using advisor-recommended vision model: {Model}", visionModel);
                modelHint = visionModel;
            }
        }

        return Resolve(AiCapability.Chat, request.Route?.Source, modelHint, author);
    }

    /// <summary>
    /// Resolve specifically for embedding requests (convenience for pipeline use).
    /// </summary>
    public AiRouteResolution ResolveEmbeddings(AiEmbeddingsRequest request)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));

        return Resolve(AiCapability.Embed, null, request.Model);
    }

    private bool HasDedicatedAdapter(Type adapterInterface)
        => AiSourceSlot.All(_graph).Any(slot => adapterInterface.IsInstanceOfType(slot.Provider));

    private AiCategoryOptions? GetCategoryOptions(string category) => category switch
    {
        AiCapability.Chat => _options.Chat,
        AiCapability.Embed => _options.Embed,
        AiCapability.Ocr => _options.Ocr,
        _ => null
    };

    // The named source is a composed slot; whether it serves the verb is its adapter's interface.
    private AiSourceSlot ResolveSource(string name, AiVerb verb)
    {
        var slot = AiSourceSlot.Of(_graph, name)
            ?? throw new InvalidOperationException(
                $"Source '{name}' not found. Usable sources for capability '{verb}': {FormatChoices(UsableSources(verb))}");

        if (!AiSourceComposition.InterfaceOf(verb).IsInstanceOfType(slot.Provider))
        {
            throw new InvalidOperationException(
                $"Source '{slot.Provider.Id}' does not support capability '{verb}'. " +
                $"Usable sources: {FormatChoices(UsableSources(verb))}");
        }

        return slot;
    }

    // AI-0050: the source a caller's prompt goes to when the elected one, `refused`, does not take it: the verb's record
    // for callers, else a refusal naming the setting that would consent.
    private AiSourceSlot CallerSource(AiVerb verb, AiSourceSlot refused)
    {
        var record = _election.ForCaller(verb);
        if (record.Source is not { } source) throw AiCallerReach.NoneServes(refused.Provider, verb);

        _logger?.LogDebug(
            "A caller's {Verb} prompt passes over {Refused}, which can act on its host, for {Source}",
            verb, refused.Provider.Id, source);
        return ResolveSource(source, verb);
    }

    // The composed sources whose adapter carries the verb, by priority.
    private IReadOnlyList<string> UsableSources(AiVerb verb)
        => AiSourceSlot.All(_graph)
            .Where(slot => AiSourceComposition.InterfaceOf(verb).IsInstanceOfType(slot.Provider))
            .OrderByDescending(static slot => slot.Profile.Priority)
            .ThenBy(static slot => slot.Provider.Id, StringComparer.OrdinalIgnoreCase)
            .Select(static slot => slot.Provider.Id)
            .ToArray();

    private static string FormatChoices(IEnumerable<string> choices)
    {
        var values = choices.ToArray();
        return values.Length == 0 ? "(none)" : string.Join(", ", values);
    }

    /// <summary>
    /// AI-0035: a routing resolution for a caller-supplied URL override (Ai§8 F1, the per-request route): the named
    /// adapter, with the URL as the route the request carries in <c>InternalConnectionString</c>.
    /// </summary>
    private AiRouteResolution SynthesizeOverrideResolution(
        string url, string? provider, string category, string? model)
    {
        var providerKey = string.IsNullOrWhiteSpace(provider) ? "ollama" : provider!.Trim();

        var adapter = AiSourceSlot.Of(_graph, providerKey)?.Provider
            ?? throw new InvalidOperationException(
                $"AI-0035 URL override: no adapter registered for provider '{providerKey}'. " +
                $"Available adapters: {FormatChoices(AiSourceSlot.All(_graph).Select(static slot => slot.Provider.Id))}");

        _logger?.LogDebug(
            "URL override resolved: provider={Provider} url={Url} adapter={AdapterId} model={Model}",
            providerKey, url, adapter.Id, model);

        return new AiRouteResolution($"override::{providerKey}", adapter, null, url, category, model);
    }
}

/// <summary>
/// Where one request goes: the source's name, its adapter, its slot (null for a URL override), the URL an override
/// names, and the model. The route the request carries is read when the call is sent, after the call has met the
/// source's node (<see cref="AiTraceScope"/>): the slot's serving server's, else the override's URL.
/// </summary>
internal readonly record struct AiRouteResolution(
    string Source,
    IAiProvider Adapter,
    AiSourceSlot? Slot,
    string? OverrideUrl,
    string Category,
    string? EffectiveModel,
    string? SelectedModel = null)
{
    /// <summary>Whether the selected model came from request or routing intent, rather than the provider default.</summary>
    public bool ValidateModel => Slot is not null && !string.IsNullOrWhiteSpace(SelectedModel);

    /// <summary>The route the request carries: the serving server's (<see cref="AiSourceSlot.Serving"/>) now, or the
    /// override's URL.</summary>
    public string? Route => Slot is { } slot ? slot.Serving().Route : OverrideUrl;
}
