using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Linq;
using System.Net.Mime;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Koan.Core.Json;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Core;
using Koan.Data.Core.Commands;
using Koan.Data.Core.Model;
using Koan.Data.Core.Querying;
using Koan.Web.Attributes;
using Koan.Web.Authorization;
using Koan.Web.Endpoints;
using Koan.Web.Hooks;
using Koan.Web.Infrastructure;
using Koan.Web.Options;
using Koan.Web.PatchOps;
using Koan.Web.Queries;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace Koan.Web.Controllers;

/// <summary>
/// Tier 1: Read-only entity surface (<c>GET ""</c>, <c>POST "query"</c>, <c>GET "new"</c>, <c>GET "{id}"</c>).
/// Single-generic over <typeparamref name="TEntity"/>, resolving key parsing and identity operations through <see cref="EntityShape{TEntity}"/>.
/// </summary>
[ApiController]
public abstract class EntityReadController<TEntity> : ControllerBase
    where TEntity : class, IEntity
{
    private IEntityEndpointService<TEntity>? _endpointService;
    private EntityOperation? _operation;
    private object? _input;
    private static readonly ConcurrentDictionary<Type, bool> MapsKeys = new();

    protected EntityReadController()
    {
    }

    protected EntityReadController(IEntityEndpointService<TEntity> endpointService)
    {
        _endpointService = endpointService;
    }

    protected IEntityEndpointService<TEntity> EndpointService =>
        _endpointService ?? HttpContext.RequestServices.GetRequiredService<IEntityEndpointService<TEntity>>();

    private protected EntityEndpointOptions EndpointOptions => HttpContext.RequestServices.GetRequiredService<IOptions<EntityEndpointOptions>>().Value;

    private protected EntityRequestContextBuilder ContextBuilder => HttpContext.RequestServices.GetRequiredService<EntityRequestContextBuilder>();

    /// <summary>The collection view used only when the request omits an explicit view.</summary>
    protected virtual string DefaultCollectionView => EndpointOptions.DefaultView;

    /// <summary>Whether this controller supports the <c>?view=</c> query parameter.</summary>
    protected virtual bool SupportsViews => false;

    /// <summary>Whether relationship expansion (<c>?with=</c>) is enabled on this controller's endpoints.</summary>
    protected virtual bool AllowRelationshipExpansion => !Operation.Declared && EndpointOptions.AllowRelationshipExpansion;

    protected virtual string GetDisplay(TEntity e)
        => e?.ToString() ?? "";

    private protected EntityRequestContext CreateRequestContext(QueryOptions options, CancellationToken ct)
    {
        var context = ContextBuilder.Build(options, ct, HttpContext, HttpContext?.User);
        context.Owner = this;
        context.Input = _input;
        return context;
    }

    /// <summary>What the operation answering this request serves and takes (WEB-0087).</summary>
    private protected EntityOperation Operation
        => _operation ??= EntityOperation.Of((ControllerContext?.ActionDescriptor as ControllerActionDescriptor)?.MethodInfo, GetType());

    /// <summary>
    /// Resolves a route segment (or slug/handle) into the entity identifier string to parse via <see cref="EntityShape.TryParseKey"/>.
    /// Return <c>null</c> to answer 404 (<see cref="Answers.Nothing"/>).
    /// </summary>
    protected virtual ValueTask<string?> KeyOf(string segment, CancellationToken ct)
        => ValueTask.FromResult<string?>(segment);

    /// <summary>Resolves a route segment through <see cref="KeyOf"/> (if overridden) and parses it via <see cref="EntityShape{TEntity}"/>.</summary>
    private protected async ValueTask<(bool Found, object? Key)> Keyed(string segment, CancellationToken ct)
    {
        var maps = MapsKeys.GetOrAdd(GetType(), static type => type.GetMethod(nameof(KeyOf), BindingFlags.Instance | BindingFlags.NonPublic,
            [typeof(string), typeof(CancellationToken)])?.DeclaringType != typeof(EntityReadController<TEntity>));
        var resolved = maps ? await KeyOf(segment, ct) : segment;
        if (resolved is null) return (false, null);
        if (!EntityShape<TEntity>.Current.TryParseKey(resolved, out var typedKey) || typedKey is null)
            return (false, null);
        return (true, typedKey);
    }

    private protected IActionResult? Admit(JsonObject? body = null, bool bodyIsWords = false)
    {
        var query = HttpContext.Request.Query;
        if (query.TryGetValue(KoanWebConstants.Query.Set, out var named) && PartitionsAttribute.Refusal(GetType(), named.ToString()) is { } unserved)
            return this.Refused(unserved);
        if (bodyIsWords && body is not null
            && body.TryGetPropertyValue(KoanWebConstants.Query.Set, out var inBodyNode)
            && inBodyNode is JsonValue inBody
            && inBody.TryGetValue<string>(out var setName)
            && PartitionsAttribute.Refusal(GetType(), setName) is { } unservedInBody)
            return this.Refused(unservedInBody);

        var operation = Operation;
        if (operation.Declared)
        {
            var request = HttpContext.Request;
            if (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method))
            {
                if (query.Keys.Any(word => !AdmitsQueryWord(operation, word)))
                    request.QueryString = QueryString.Create(query.Where(word => AdmitsQueryWord(operation, word.Key)));
            }
            else
                foreach (var word in query.Keys)
                    if (!AdmitsQueryWord(operation, word)) return this.Refused(EntityOperation.NotTaken(word));
            if (bodyIsWords && body is not null)
                foreach (var word in body)
                    if (!operation.Takes(word.Key)) return this.Refused(EntityOperation.NotTaken(word.Key));
        }

        return operation.Input is null ? null : BindInput(operation, body);
    }

    private bool AdmitsQueryWord(EntityOperation operation, string word)
    {
        if (string.Equals(word, "with", StringComparison.OrdinalIgnoreCase))
            return operation.SupportsWith && AllowRelationshipExpansion;
        if (string.Equals(word, "view", StringComparison.OrdinalIgnoreCase))
            return operation.SupportsView || SupportsViews;
        return operation.Takes(word);
    }

    private IActionResult? BindInput(EntityOperation operation, JsonObject? body)
    {
        var query = HttpContext.Request.Query;
        var options = HttpContext.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.JsonSerializerOptions;
        var values = new JsonObject();
        foreach (var member in operation.InputMembers)
        {
            var name = EntityOperation.WireName(member);
            var many = member.PropertyType != typeof(string) && typeof(System.Collections.IEnumerable).IsAssignableFrom(member.PropertyType);
            JsonNode? token = null;
            if (TryGetPropertyIgnoreCase(body, name, out var bodyToken))
            {
                token = bodyToken;
            }
            else if (query.TryGetValue(name, out var given))
            {
                if (many)
                {
                    var array = new JsonArray();
                    foreach (var value in given) array.Add(JsonValue.Create(value));
                    token = array;
                }
                else
                {
                    try
                    {
                        token = ScalarValueCoercer.Coerce(given.ToString(), member.PropertyType, options);
                    }
                    catch (Exception error) when (error is JsonException or FormatException or InvalidCastException or ArgumentException or OverflowException or NotSupportedException)
                    {
                        return this.Refused(EntityOperation.CannotTake(name));
                    }
                }
            }

            if (token is null || token.GetValueKind() == JsonValueKind.Null) continue;
            if (EntityOperation.Unfit(name, token, member.PropertyType, options) is { } unfit) return this.Refused(unfit);
            values[member.Name] = token.DeepClone();
        }

        _input = values.Deserialize(operation.Input!, options);
        return null;
    }

    private static bool TryGetPropertyIgnoreCase(JsonObject? obj, string name, out JsonNode? value)
    {
        if (obj is null)
        {
            value = null;
            return false;
        }
        if (obj.TryGetPropertyValue(name, out value))
            return true;
        foreach (var kv in obj)
        {
            if (string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                value = kv.Value;
                return true;
            }
        }
        value = null;
        return false;
    }

    private protected IActionResult ResolveShortCircuit(EntityEndpointResult result)
    {
        if (result.DeniedDecision is { } decision) return Answers.Denied(HttpContext, decision);
        return result.ShortCircuitResult ?? PrepareResponse(result.ShortCircuitPayload ?? result.Payload);
    }

    private protected static Dictionary<string, string?> ToQueryDictionary(IQueryCollection query)
    {
        var dict = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in query)
        {
            dict[kv.Key] = kv.Value.ToString();
        }
        return dict;
    }

    private protected string? GetRelationshipParameter(IQueryCollection query)
    {
        if (!AllowRelationshipExpansion || !EndpointOptions.AllowRelationshipExpansion) return null;
        return query.TryGetValue("with", out var value) ? value.ToString() : null;
    }

    private protected string? GetShapeParameter(IQueryCollection query)
    {
        if (!query.TryGetValue("shape", out var value)) return null;
        var shape = value.ToString();
        return EndpointOptions.IsShapeAllowed(shape) ? shape : null;
    }

    private protected static bool GetBooleanQueryValue(IQueryCollection query, string key)
    {
        return query.TryGetValue(key, out var value) &&
               bool.TryParse(value.ToString(), out var result) && result;
    }

    protected virtual PaginationPolicy GetPaginationPolicy()
    {
        if (HttpContext?.RequestServices is null)
        {
            throw new InvalidOperationException("RequestServices is not available.");
        }

        return PaginationPolicy.Resolve(HttpContext.RequestServices, Operation.Pagination);
    }

    protected virtual QueryOptions BuildOptions()
        => EntityQueryParser.Parse<TEntity>(HttpContext.Request.Query, EndpointOptions);

    private protected bool TryBuildOptions(out QueryOptions options, out IActionResult? failure)
    {
        try
        {
            options = BuildOptions();
            failure = null;
            return true;
        }
        catch (Koan.Data.Abstractions.Sorting.InvalidSortFieldException ex)
        {
            options = default!;
            failure = this.Refused(Reason.Invalid(ex.Field, ex.Message));
            return false;
        }
        catch (NotSupportedException ex)
        {
            options = default!;
            failure = this.Refused(Reason.Invalid("sort", ex.Message));
            return false;
        }
    }

    /// <summary>
    /// Declares that <c>?q=</c> on this controller's collection and <c>POST query</c> endpoints is a provider-native
    /// query - a SQL predicate on relational connectors - run as written. Off by default.
    /// </summary>
    protected virtual bool AllowRawQuery => false;

    protected virtual ObjectResult PrepareResponse(object? content)
    {
        Response.Headers["Vary"] = "Accept";
        return new ObjectResult(content);
    }

    private protected void ApplyResponseMetadata(EntityEndpointResult result)
    {
        foreach (var header in result.Headers)
        {
            Response.Headers[header.Key] = header.Value;
        }
    }

    private protected void ApplyETag(IActionResult response, TEntity? model)
    {
        if (model is not null
            && response is ObjectResult { StatusCode: null or StatusCodes.Status200OK or StatusCodes.Status201Created }
            && EntityShape<TEntity>.Current.VersionToken is { } versionToken
            && versionToken.GetBoxed(model) is { } version
            && Convert.ToString(version, CultureInfo.InvariantCulture) is { Length: > 0 } verText)
        {
            Response.Headers.ETag = $"\"{verText}\"";
        }
    }

    [HttpGet("")]
    [Produces(MediaTypeNames.Application.Json)]
    public virtual async Task<IActionResult> GetCollection(CancellationToken ct)
    {
        if (Admit() is { } refused) return refused;
        if (Operation.Keyset is Keyset<TEntity> order) return await Continue(order, ct);
        var query = HttpContext.Request.Query;
        var policy = GetPaginationPolicy();
        var paginationRequested = query.ContainsKey("page") || query.ContainsKey("pageSize") || query.ContainsKey("size");
        var clientRequestedAll = GetBooleanQueryValue(query, "all");

        int page = 1;
        if (query.TryGetValue("page", out var vp) && int.TryParse(vp, out var parsedPage))
        {
            if (parsedPage < 0)
            {
                return this.Refused(Reason.Invalid("page", "page must be >= 0"));
            }

            page = parsedPage < 1 ? 1 : parsedPage;
        }

        int requestedSize = policy.DefaultSize;
        if (query.TryGetValue("pageSize", out var vps) && int.TryParse(vps, out var parsedSize))
        {
            requestedSize = parsedSize;
        }
        else if (query.TryGetValue("size", out var vs) && int.TryParse(vs, out var aliasSize))
        {
            requestedSize = aliasSize;
        }

        if (requestedSize < 1)
        {
            requestedSize = policy.DefaultSize;
        }

        var pageSize = Math.Min(requestedSize, policy.MaxSize);

        var applyPagination = policy.Mode switch
        {
            PaginationMode.On => true,
            PaginationMode.Required => true,
            PaginationMode.Optional => paginationRequested && !clientRequestedAll,
            PaginationMode.Off => false,
            _ => true
        };

        if (!TryBuildOptions(out var options, out var optionsFailure))
            return optionsFailure!;
        if (!query.TryGetValue("view", out var requestedView) || string.IsNullOrWhiteSpace(requestedView))
            options.View = DefaultCollectionView;
        options.Page = applyPagination ? page : 0;
        options.PageSize = applyPagination ? pageSize : 0;

        if (!string.IsNullOrWhiteSpace(policy.DefaultSort) && options.Sort.Count == 0)
        {
            try
            {
                options.Sort.AddRange(Koan.Data.Core.Sorting.SortSpecParser.ParseStrict<TEntity>(policy.DefaultSort));
            }
            catch (Koan.Data.Abstractions.Sorting.InvalidSortFieldException ex)
            {
                return this.Refused(Reason.Invalid(ex.Field, $"Invalid PaginationAttribute.DefaultSort: {ex.Message}"));
            }
            catch (NotSupportedException ex)
            {
                return this.Refused(Reason.Invalid("sort", $"Invalid PaginationAttribute.DefaultSort: {ex.Message}"));
            }
        }

        var context = CreateRequestContext(options, ct);
        var request = new EntityCollectionRequest
        {
            Context = context,
            FilterJson = query.TryGetValue("filter", out var f) ? f.ToString() : null,
            Set = query.TryGetValue("set", out var setVal) ? setVal.ToString() : null,
            IgnoreCase = GetBooleanQueryValue(query, "ignoreCase"),
            With = GetRelationshipParameter(query),
            Shape = GetShapeParameter(query) ?? options.Shape,
            ForcePagination = applyPagination,
            ApplyPagination = applyPagination,
            PaginationRequested = paginationRequested,
            ClientRequestedAll = clientRequestedAll,
            Policy = policy,
            IncludeTotalCount = applyPagination && policy.IncludeCount,
            AbsoluteMaxRecords = policy.AbsoluteMaxRecords,
            Accept = HttpContext.Request.Headers["Accept"].ToString(),
            BasePath = HttpContext.Request.Path.HasValue ? HttpContext.Request.Path.Value : "/",
            IncludeAccess = GetBooleanQueryValue(query, Koan.Web.Authorization.AccessProjection.QueryToggle),
            QueryParameters = ToQueryDictionary(query),
            AllowRawQuery = AllowRawQuery
        };

        var result = await EndpointService.GetCollection(request);
        ApplyResponseMetadata(result);

        if (result.IsShortCircuited)
        {
            return ResolveShortCircuit(result);
        }

        return PrepareResponse(result.Payload ?? result.Items);
    }

    private async Task<IActionResult> Continue(Keyset<TEntity> order, CancellationToken ct)
    {
        var query = HttpContext.Request.Query;
        var policy = GetPaginationPolicy();
        var size = policy.DefaultSize;
        if (query.TryGetValue(KoanWebConstants.Query.Size, out var asked)
            && !int.TryParse(asked.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out size))
            return this.Refused(Reason.Invalid(KoanWebConstants.Query.Size, $"'{KoanWebConstants.Query.Size}' is a whole number of rows, at most {policy.MaxSize}."));
        size = policy.Clamp(1, size).Size;

        var protection = HttpContext.RequestServices.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>();
        var purpose = GetType().FullName ?? GetType().Name;
        Koan.Data.Core.Querying.KeysetKey? after = null;
        if (query.TryGetValue(KoanWebConstants.Query.After, out var sealedAfter) && !string.IsNullOrEmpty(sealedAfter.ToString())
            && (after = SealedCursor.Open(protection, purpose, order, sealedAfter.ToString())) is null)
            return this.Refused(SealedCursor.Refusal());

        if (!TryBuildOptions(out var options, out var optionsFailure))
            return optionsFailure!;
        if (!query.TryGetValue("view", out var requestedView) || string.IsNullOrWhiteSpace(requestedView))
            options.View = DefaultCollectionView;
        options.Page = 0;
        options.PageSize = 0;

        var request = new EntityCollectionRequest
        {
            Context = CreateRequestContext(options, ct),
            Set = query.TryGetValue(KoanWebConstants.Query.Set, out var set) ? set.ToString() : null,
            With = GetRelationshipParameter(query),
            Policy = policy,
            AbsoluteMaxRecords = policy.AbsoluteMaxRecords,
            Accept = HttpContext.Request.Headers["Accept"].ToString(),
            BasePath = HttpContext.Request.Path.HasValue ? HttpContext.Request.Path.Value : "/",
            QueryParameters = ToQueryDictionary(query),
            AllowRawQuery = AllowRawQuery,
            Keyset = new KeysetRead(order, after, size, key => SealedCursor.Seal(protection, purpose, order, key)),
        };

        var result = await EndpointService.GetCollection(request);
        ApplyResponseMetadata(result);
        if (result.IsShortCircuited) return ResolveShortCircuit(result);
        return PrepareResponse(result.Payload ?? result.Items);
    }

    [HttpPost("query")]
    [Produces(MediaTypeNames.Application.Json)]
    public virtual async Task<IActionResult> Query([FromBody] object body, CancellationToken ct)
    {
        string? filterJson = null;
        string? set = null;
        bool ignoreCase = false;

        JsonObject jobj;
        try
        {
            JsonNode? parsed = body switch
            {
                JsonNode node => node,
                JsonElement element => JsonNode.Parse(element.GetRawText()),
                JsonDocument doc => JsonNode.Parse(doc.RootElement.GetRawText()),
                string text => JsonNode.Parse(text),
                null => null,
                _ => JsonSerializer.SerializeToNode(body, body.GetType(), KoanJson.WireOptions)
            };
            if (parsed is not JsonObject obj)
            {
                return this.Refused(Reason.Invalid("Request body must be a JSON object."));
            }
            jobj = obj;
        }
        catch (JsonException)
        {
            return this.Refused(Reason.Invalid("Invalid request body."));
        }

        if (Admit(jobj, bodyIsWords: true) is { } refused) return refused;
        if (!TryBuildOptions(out var options, out var optionsFailure))
            return optionsFailure!;
        var context = CreateRequestContext(options, ct);
        if (jobj.TryGetPropertyValue("filter", out var f) && f is not null) filterJson = f.ToJsonString();
        if (jobj.TryGetPropertyValue("page", out var pageToken) && pageToken is not null && TryCoerceQueryInt(pageToken, out var pageValue))
        {
            if (pageValue < 0) return this.Refused(Reason.Invalid("page", "page must be >= 0"));
            options.Page = pageValue;
        }
        if (jobj.TryGetPropertyValue("size", out var sizeToken) && sizeToken is not null && TryCoerceQueryInt(sizeToken, out var sizeValue))
        {
            options.PageSize = sizeValue;
        }
        if (jobj.TryGetPropertyValue("set", out var st) && st is JsonValue stVal && stVal.TryGetValue<string>(out var setStr)) set = setStr;
        if (jobj.TryGetPropertyValue("sort", out var sortNode) && sortNode is not null)
        {
            IEnumerable<string>? rawSpecs = null;
            if (sortNode is JsonArray sortArray)
            {
                rawSpecs = sortArray
                    .OfType<JsonValue>()
                    .Select(v => v.TryGetValue<string>(out var s) ? s : null)
                    .Where(s => !string.IsNullOrWhiteSpace(s))!;
            }
            else if (sortNode is JsonValue sortValue && sortValue.TryGetValue<string>(out var raw) && !string.IsNullOrWhiteSpace(raw))
            {
                rawSpecs = new[] { raw };
            }

            if (rawSpecs is not null)
            {
                try
                {
                    var collected = new List<SortSpec>();
                    foreach (var spec in rawSpecs)
                    {
                        collected.AddRange(Koan.Data.Core.Sorting.SortSpecParser.ParseStrict<TEntity>(spec));
                    }
                    options.Sort.Clear();
                    options.Sort.AddRange(collected);
                }
                catch (Koan.Data.Abstractions.Sorting.InvalidSortFieldException ex)
                {
                    return this.Refused(Reason.Invalid(ex.Field, ex.Message));
                }
                catch (NotSupportedException ex)
                {
                    return this.Refused(Reason.Invalid("sort", ex.Message));
                }
            }
        }
        if (jobj.TryGetPropertyValue("", out var opt) && opt is JsonObject o)
        {
            if (o.TryGetPropertyValue("ignoreCase", out var ic) && ic is JsonValue icVal && icVal.TryGetValue<bool>(out var icBool) && icBool) ignoreCase = true;
        }

        var request = new EntityQueryRequest
        {
            Context = context,
            FilterJson = filterJson,
            Set = set,
            IgnoreCase = ignoreCase,
            Accept = HttpContext.Request.Headers["Accept"].ToString(),
            Policy = GetPaginationPolicy(),
            AllowRawQuery = AllowRawQuery
        };

        var result = await EndpointService.Query(request);
        ApplyResponseMetadata(result);
        if (result.IsShortCircuited)
        {
            return ResolveShortCircuit(result);
        }
        return PrepareResponse(result.Payload ?? result.Items);
    }

    private static bool TryCoerceQueryInt(JsonNode token, out int value)
    {
        value = 0;
        if (token is not JsonValue jv) return false;
        switch (jv.GetValueKind())
        {
            case JsonValueKind.Number:
                if (!jv.TryGetValue<long>(out var l) || l < int.MinValue || l > int.MaxValue) return false;
                value = (int)l;
                return true;
            case JsonValueKind.String:
                return jv.TryGetValue<string>(out var s)
                       && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
            default:
                return false;
        }
    }

    [HttpGet("new")]
    public virtual async Task<IActionResult> GetNew(CancellationToken ct)
    {
        if (Admit() is { } refused) return refused;
        var options = BuildOptions();
        var context = CreateRequestContext(options, ct);
        var request = new EntityGetNewRequest
        {
            Context = context,
            Accept = HttpContext.Request.Headers["Accept"].ToString()
        };
        var result = await EndpointService.GetNew(request);
        ApplyResponseMetadata(result);
        if (result.IsShortCircuited) return ResolveShortCircuit(result);
        return PrepareResponse(result.Payload ?? result.Model);
    }

    [HttpGet("search")]
    [Produces(MediaTypeNames.Application.Json)]
    public virtual async Task<IActionResult> Search(
        [FromQuery] string? q,
        [FromQuery] int topK = 10,
        [FromQuery] double? minScore = null,
        CancellationToken ct = default)
    {
        var semanticProvider = HttpContext.RequestServices.GetService<IEntitySemanticSearchProvider>();
        var canSemantic = semanticProvider is not null && semanticProvider.CanSearch(typeof(TEntity));
        var searchProvider = canSemantic ? null : HttpContext.RequestServices.GetService<IEntitySearchProvider>();
        var canSearch = searchProvider is not null
            && Koan.Data.Core.SearchableMetadata.Get(typeof(TEntity)) is not null
            && searchProvider.CanSearch(typeof(TEntity));
        if (!canSemantic && !canSearch)
            return this.Refused(Reason.Absent(Answers.Nothing));
        if (Admit() is { } refused) return refused;
        if (string.IsNullOrWhiteSpace(q))
            return this.Refused(Reason.Invalid("q", "Search query 'q' is required."));

        topK = Math.Clamp(topK, 1, 100);
        var context = CreateRequestContext(new QueryOptions(), ct);
        using var requestScope = EntityRequestContext.Enter(context);

        if (context.AuthenticationRejected)
            return Answers.Denied(HttpContext, AuthorizeDecision.Challenged());

        var authorize = HttpContext.RequestServices.GetService<IAuthorize>();
        if (await EntityAuthorization.Decide(authorize, context.User, EntityAuthorizeActions.Read, typeof(TEntity), ct).ConfigureAwait(false) is { } denied)
            return Answers.Denied(HttpContext, denied);

        var set = HttpContext.Request.Query.TryGetValue(KoanWebConstants.Query.Set, out var setVal) ? setVal.ToString() : null;
        var partition = string.IsNullOrWhiteSpace(set) ? null : set;
        using var _ = EntityContext.With(partition: partition);

        var pipeline = HttpContext.RequestServices.GetService<IEntityHookPipeline<TEntity>>();
        if (pipeline is not null)
        {
            var hookContext = pipeline.CreateContext(context);
            if (!await pipeline.BuildOptions(hookContext, context.Options).ConfigureAwait(false))
            {
                if (hookContext.ShortCircuitPayload is IActionResult shortCircuit)
                    return shortCircuit;
                return Ok(Array.Empty<EntitySearchResultHit>());
            }
        }

        if (context.Options.Filter is null)
        {
            var accessor = HttpContext.RequestServices.GetService<EntityAccess<TEntity>>();
            if (accessor is not null)
            {
                accessor.Bind(context);
                var accessFilter = new AccessFilter<TEntity>();
                accessor.Constrain(accessFilter, AccessAction.Read);
                context.Options.Filter = accessFilter.Filter;
            }
        }

        var rowConstraint = Koan.Data.Abstractions.Filtering.Filter.Snapshot(context.Options.Filter);
        Func<TEntity, bool>? rowFilter = rowConstraint is not null && !Koan.Data.Abstractions.Filtering.Filter.HasCounterpart(rowConstraint)
            ? Koan.Data.Abstractions.Filtering.InMemoryFilterEvaluator.Compile<TEntity>(rowConstraint)
            : null;

        var visibleHits = new List<EntitySearchResultHit>();
        if (canSemantic)
        {
            var hits = await semanticProvider!.Search(typeof(TEntity), q, topK, minScore, rowConstraint, ct).ConfigureAwait(false);
            foreach (var hit in hits)
            {
                if (hit.Entity is not TEntity entity) continue;
                if (rowFilter is not null && !rowFilter(entity)) continue;
                visibleHits.Add(new EntitySearchResultHit(entity, hit.Score));
            }
        }
        else
        {
            var hits = await searchProvider!.Search(typeof(TEntity), q, topK, minScore, filter: rowConstraint, partition: partition, ct: ct).ConfigureAwait(false);
            foreach (var hit in hits)
            {
                if (hit.Entity is not TEntity entity) continue;
                if (rowFilter is not null && !rowFilter(entity)) continue;
                visibleHits.Add(new EntitySearchResultHit(entity, hit.Score, hit.Snippet));
            }
        }

        return Ok(visibleHits);
    }

    private sealed record EntitySearchResultHit(
        TEntity Item,
        double Score,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Snippet = null);

    [HttpGet("{id}")]
    public virtual async Task<IActionResult> GetById([FromRoute] string id, CancellationToken ct)
    {
        if (Admit() is { } refused) return refused;
        var (found, key) = await Keyed(id, ct);
        if (!found || key is null) return this.Refused(Reason.Absent(Answers.Nothing));
        var options = BuildOptions();
        var context = CreateRequestContext(options, ct);
        var query = HttpContext.Request.Query;
        var request = new EntityGetByIdRequest
        {
            Context = context,
            Id = key,
            Set = query.TryGetValue("set", out var setVal) ? setVal.ToString() : null,
            With = GetRelationshipParameter(query),
            Accept = HttpContext.Request.Headers["Accept"].ToString()
        };
        var result = await EndpointService.GetById(request);
        ApplyResponseMetadata(result);
        if (result.IsShortCircuited) return ResolveShortCircuit(result);
        var response = PrepareResponse(result.Payload ?? result.Model);
        ApplyETag(response, result.Model);
        return response;
    }
}

/// <summary>
/// Tier 2: Single-entity read + write surface (adds <c>POST ""</c>, <c>PUT "{id}"</c>, <c>PATCH "{id}"</c>, <c>DELETE "{id}"</c>).
/// </summary>
public abstract class EntityWriteController<TEntity> : EntityReadController<TEntity>
    where TEntity : class, IEntity
{
    protected EntityWriteController()
    {
    }

    protected EntityWriteController(IEntityEndpointService<TEntity> endpointService) : base(endpointService)
    {
    }

    private (IActionResult? Refused, IReadOnlyCollection<string>? Writes) Written(EntityOperation operation, IEnumerable<string> names)
    {
        if (operation.Writes is null) return (null, null);
        var writes = new List<string>();
        foreach (var name in names)
        {
            if (operation.Written(name) is { } member) writes.Add(member.Name);
            else if (!operation.InputMembers.Any(input => EntityOperation.Named(input, name)))
                return (this.Refused(Reason.Invalid(name, $"This address does not write '{name}'.")), null);
        }
        return (null, writes);
    }

    private async Task<(JsonObject? Words, IActionResult? Refused)> Sent(EntityOperation operation, CancellationToken ct)
    {
        if (!HttpContext.Request.HasFormContentType) return (await SentBody(ct), null);
        var formReader = HttpContext.RequestServices.GetService<IFormWriteReader>();
        if (formReader is null)
        {
            return (null, new Problem(StatusCodes.Status415UnsupportedMediaType,
                "HTML form submissions require Sylin.Koan.Web.Forms.").ToResult());
        }
        var (words, unfit) = await formReader.ReadAsync(HttpContext, operation, ct);
        return unfit is null ? (words, null) : (null, this.Refused(unfit));
    }

    /// <summary>
    /// The address a row this controller wrote answers at, as a path under the application's base (WEB-0088).
    /// </summary>
    protected virtual string AddressOf(TEntity row)
    {
        var sent = HttpContext.Request.Path.ToUriComponent();
        var created = (ControllerContext?.ActionDescriptor as ControllerActionDescriptor)?.MethodInfo.GetBaseDefinition().Name == nameof(Upsert);
        var idText = EntityShape<TEntity>.Current.FormatKey(EntityShape<TEntity>.Current.GetIdBoxed(row)) ?? "";
        return created ? sent.TrimEnd('/') + "/" + Uri.EscapeDataString(idText) : sent;
    }

    private IActionResult Answered(EntityModelResult<TEntity> result, bool created, bool deleted = false)
    {
        var body = result.Payload ?? result.Model;
        IActionResult response;
        if (!Operation.Declared)
        {
            response = PrepareResponse(body);
        }
        else
        {
            var address = deleted || result.Model is null ? Listed() : AddressOf(result.Model);
            if (HttpContext.RequestServices.GetService<IWriteAnswerStrategy>() is { } strategy)
            {
                response = strategy.Answer(this, address, body, created);
            }
            else
            {
                HttpContext.Response.Headers.CacheControl = KoanWebConstants.Policies.NoStore;
                HttpContext.Response.Headers.Location = Answers.EncodeLocation(HttpContext.Request, address);
                response = new ObjectResult(body)
                {
                    StatusCode = created ? StatusCodes.Status201Created : StatusCodes.Status200OK,
                    ContentTypes = { KoanWebConstants.ContentTypes.ApplicationJson }
                };
            }
        }

        if (!deleted)
        {
            ApplyETag(response, result.Model);
        }
        return response;
    }

    private string Listed()
    {
        var sent = HttpContext.Request.Path.ToUriComponent().TrimEnd('/');
        var last = sent.LastIndexOf('/');
        return last <= 0 ? "/" : sent[..last];
    }

    private async Task<JsonObject?> SentBody(CancellationToken ct)
    {
        var body = HttpContext.Request.Body;
        if (!body.CanSeek) throw new InvalidOperationException("A declared create's body was not kept readable after binding.");
        body.Position = 0;
        using var reader = new System.IO.StreamReader(body, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        var raw = await reader.ReadToEndAsync(ct);
        body.Position = 0;
        return string.IsNullOrWhiteSpace(raw) ? null : JsonNode.Parse(raw) as JsonObject;
    }

    private bool TryReadIfMatch(out object? expectedVersion, out IActionResult? failure)
    {
        if (!Request.Headers.TryGetValue(HeaderNames.IfMatch, out var rawIfMatch) || rawIfMatch.Count == 0)
        {
            expectedVersion = null;
            failure = null;
            return true;
        }

        if (!EntityTagHeaderValue.TryParseList(rawIfMatch, out var tags) || tags.Count == 0)
        {
            expectedVersion = null;
            failure = new Problem(StatusCodes.Status412PreconditionFailed, "Invalid If-Match header.", "concurrency").ToResult();
            return false;
        }

        if (tags.Any(tag => tag == EntityTagHeaderValue.Any))
        {
            expectedVersion = null;
            failure = null;
            return true;
        }

        if (EntityShape<TEntity>.Current.VersionToken is not { } versionToken)
        {
            expectedVersion = null;
            failure = null;
            return true;
        }

        var rawTag = tags[0].Tag.ToString();
        var unquoted = rawTag.Length >= 2 && rawTag[0] == '"' && rawTag[^1] == '"'
            ? rawTag[1..^1]
            : rawTag;

        if (!TryParseVersionToken(versionToken, unquoted, out expectedVersion))
        {
            failure = new Problem(StatusCodes.Status412PreconditionFailed, "If-Match ETag does not match the entity version format.", "concurrency").ToResult();
            return false;
        }

        failure = null;
        return true;
    }

    private static bool TryParseVersionToken(VersionTokenSpec token, string raw, out object? parsed)
    {
        if (token.PropertyType == typeof(long))
        {
            if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l))
            {
                parsed = l;
                return true;
            }
            parsed = null;
            return false;
        }

        if (token.PropertyType == typeof(int))
        {
            if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i))
            {
                parsed = i;
                return true;
            }
            parsed = null;
            return false;
        }

        if (string.IsNullOrEmpty(raw))
        {
            parsed = null;
            return false;
        }

        parsed = raw;
        return true;
    }

    [HttpPost("")]
    public virtual async Task<IActionResult> Upsert([FromBody][ValidateNever] TEntity model, CancellationToken ct)
    {
        if (model is null) return this.Refused(Reason.Invalid("Request body is required."));
        var operation = Operation;
        JsonObject? body = null;
        IReadOnlyCollection<string>? writes = null;
        if (operation.Declared && (operation.Writes is not null || operation.Input is not null || HttpContext.Request.HasFormContentType))
        {
            var (sent, unfit) = await Sent(operation, ct);
            if (unfit is not null) return unfit;
            body = sent;
            var written = Written(operation, body?.Select(member => member.Key) ?? []);
            if (written.Refused is { } stranger) return stranger;
            writes = written.Writes;
        }
        if (Admit(body) is { } refused) return refused;
        return await ExecuteUpsert(model, ct, null, writes, operation.Declared, expectedVersion: null);
    }

    [HttpPut("{id}")]
    public virtual async Task<IActionResult> Put([FromRoute] string id, CancellationToken ct)
    {
        if (Admit() is { } refused) return refused;
        if (!TryReadIfMatch(out var expectedVersion, out var ifMatchFailure)) return ifMatchFailure!;
        var (found, key) = await Keyed(id, ct);
        if (!found || key is null) return this.Refused(Reason.Absent(Answers.Nothing));

        Microsoft.AspNetCore.Http.HttpRequestRewindExtensions.EnableBuffering(HttpContext.Request);
        string raw;
        using (var reader = new System.IO.StreamReader(HttpContext.Request.Body, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true))
        {
            raw = await reader.ReadToEndAsync(ct);
            HttpContext.Request.Body.Position = 0;
        }

        if (string.IsNullOrWhiteSpace(raw))
            return this.Refused(Reason.Invalid("Request body is required."));

        JsonObject body;
        try
        {
            if (JsonNode.Parse(raw) is not JsonObject parsed)
                return this.Refused(Reason.Invalid("Invalid PUT body: Request body must be a JSON object."));
            body = parsed;
        }
        catch (Exception ex)
        {
            return this.Refused(Reason.Invalid($"Invalid PUT body: {ex.Message}"));
        }

        var jsonOptions = HttpContext.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.JsonSerializerOptions;
        var keyType = EntityShape<TEntity>.Current.KeyType;

        if (body.TryGetPropertyValue("id", out var idNode) && idNode is not null && idNode.GetValueKind() != JsonValueKind.Null)
        {
            object? bodyId;
            try
            {
                bodyId = idNode.Deserialize(keyType, jsonOptions);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
                return this.Refused(Reason.Invalid($"Invalid PUT body: {ex.Message}"));
            }
            if (bodyId is not null && !Equals(bodyId, key))
            {
                return this.Refused(Reason.Conflict(KoanWebConstants.Codes.Put.IdMismatch, "Route id does not match body id."));
            }
        }
        body["id"] = JsonSerializer.SerializeToNode(key, keyType, jsonOptions);

        TEntity? model;
        try
        {
            var effective = ContextBuilder.Build(new QueryOptions(), ct, HttpContext);
            var fields = await FieldAccess.Prepare(typeof(TEntity), effective.Services, effective.User, ct);
            fields.DemandReplacement();
            model = body.Deserialize<TEntity>(fields.CreateSerializerOptions(jsonOptions));
        }
        catch (UnauthorizedAccessException error)
        {
            return new Problem(StatusCodes.Status403Forbidden, error.Message, KoanWebConstants.Codes.FieldAccess.Denied).ToResult();
        }
        catch (Exception error) when (error is JsonException or NotSupportedException)
        {
            return new Problem(StatusCodes.Status400BadRequest, error.Message, KoanWebConstants.Codes.FieldAccess.Unsupported).ToResult();
        }
        if (model is null) return this.Refused(Reason.Invalid("Request body could not be bound to the entity."));
        return await ExecuteUpsert(model, ct, key, writes: null, insert: false, expectedVersion: expectedVersion);
    }

    private async Task<IActionResult> ExecuteUpsert(TEntity model, CancellationToken ct, object? routeId,
        IReadOnlyCollection<string>? writes, bool insert, object? expectedVersion)
    {
        var options = BuildOptions();
        var context = CreateRequestContext(options, ct);
        var query = HttpContext.Request.Query;
        var request = new EntityUpsertRequest<TEntity>
        {
            Context = context,
            Model = model,
            RouteId = routeId,
            Set = query.TryGetValue("set", out var setVal) ? setVal.ToString() : null,
            Accept = HttpContext.Request.Headers["Accept"].ToString(),
            Insert = insert,
            Writes = writes,
            ExpectedVersion = expectedVersion
        };
        var result = await EndpointService.Upsert(request);
        ApplyResponseMetadata(result);
        if (result.IsShortCircuited) return ResolveShortCircuit(result);
        return Answered(result, insert || Equals(result.Context.Items.TryGetValue(EntityMutationProbe.OperationKey, out var done) ? done : null, "create"));
    }

    [HttpDelete("{id}")]
    public virtual async Task<IActionResult> Delete([FromRoute] string id, CancellationToken ct)
    {
        JsonObject? words = null;
        if (Operation.Declared && HttpContext.Request.HasFormContentType)
        {
            var (sent, unfit) = await Sent(Operation, ct);
            if (unfit is not null) return unfit;
            words = sent;
        }
        if (Admit(words, bodyIsWords: words is not null) is { } refused) return refused;
        if (!TryReadIfMatch(out var expectedVersion, out var ifMatchFailure)) return ifMatchFailure!;
        var (found, key) = await Keyed(id, ct);
        if (!found || key is null) return this.Refused(Reason.Absent(Answers.Nothing));
        var options = BuildOptions();
        var context = CreateRequestContext(options, ct);
        var query = HttpContext.Request.Query;
        var request = new EntityDeleteRequest
        {
            Context = context,
            Id = key,
            Set = query.TryGetValue("set", out var setVal) ? setVal.ToString() : null,
            Accept = HttpContext.Request.Headers["Accept"].ToString(),
            ExpectedVersion = expectedVersion
        };
        var result = await EndpointService.Delete(request);
        ApplyResponseMetadata(result);
        if (result.IsShortCircuited) return ResolveShortCircuit(result);
        return Answered(result, created: false, deleted: true);
    }

    [HttpPatch("{id}")]
    [Consumes(
        Infrastructure.KoanWebConstants.ContentTypes.ApplicationJsonPatch,
        Infrastructure.KoanWebConstants.ContentTypes.ApplicationMergePatch,
        Infrastructure.KoanWebConstants.ContentTypes.ApplicationJson)]
    public virtual async Task<IActionResult> Patch([FromRoute] string id, CancellationToken ct)
    {
        if (!TryReadIfMatch(out var expectedVersion, out var ifMatchFailure)) return ifMatchFailure!;

        string raw;
        string mediaType;
        if (Operation.Declared && HttpContext.Request.HasFormContentType)
        {
            var (sent, unfit) = await Sent(Operation, ct);
            if (unfit is not null) return unfit;
            raw = sent!.ToJsonString();
            mediaType = Infrastructure.KoanWebConstants.ContentTypes.ApplicationJson;
        }
        else
        {
            Microsoft.AspNetCore.Http.HttpRequestRewindExtensions.EnableBuffering(HttpContext.Request);
            using (var reader = new System.IO.StreamReader(HttpContext.Request.Body, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true))
            {
                raw = await reader.ReadToEndAsync(ct);
                HttpContext.Request.Body.Position = 0;
            }

            var contentType = HttpContext.Request.ContentType ?? Infrastructure.KoanWebConstants.ContentTypes.ApplicationJson;
            mediaType = contentType.Split(';', 2)[0].Trim();
        }

        object? patch;
        var kind = EntityPatchKind.PartialJson;
        var operation = Operation;
        JsonObject? words = null;
        IReadOnlyCollection<string>? writes = null;
        JsonNode? payloadId = null;
        var jsonOptions = HttpContext.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.JsonSerializerOptions;
        try
        {
            if (string.Equals(mediaType, Infrastructure.KoanWebConstants.ContentTypes.ApplicationJsonPatch, StringComparison.OrdinalIgnoreCase))
            {
                var ops = PatchNormalizer.ParseJsonPatch(raw);
                var written = Written(operation, ops
                    .SelectMany(change => new[] { change.Path, string.Equals(change.Op, "move", StringComparison.OrdinalIgnoreCase) ? change.From : null })
                    .Where(path => !string.IsNullOrEmpty(path))
                    .Select(path => path!.TrimStart('/').Split('/')[0]));
                if (written.Refused is { } stranger) return stranger;
                patch = ops;
                kind = EntityPatchKind.JsonPatch6902;
            }
            else
            {
                var token = string.IsNullOrWhiteSpace(raw) ? null : JsonNode.Parse(raw);
                if (operation.Declared && operation.Unfit(token, jsonOptions) is { } unfit)
                    return this.Refused(unfit);
                if (token is JsonObject tokenObj)
                    tokenObj.TryGetPropertyValue("id", out payloadId);
                if (operation.Writes is not null || operation.Input is not null)
                {
                    if (token is not JsonObject members) return this.Refused(EntityOperation.NotOneObject);
                    var written = Written(operation, members.Select(member => member.Key));
                    if (written.Refused is { } stranger) return stranger;
                    writes = written.Writes;
                    words = members;
                    var kept = (JsonObject)members.DeepClone();
                    foreach (var input in members.Where(member => operation.InputMembers.Any(item => EntityOperation.Named(item, member.Key))).ToArray())
                        kept.Remove(input.Key);
                    token = kept;
                }

                patch = token;
                if (string.Equals(mediaType, Infrastructure.KoanWebConstants.ContentTypes.ApplicationMergePatch, StringComparison.OrdinalIgnoreCase))
                    kind = EntityPatchKind.MergePatch7386;
            }
        }
        catch (Exception ex)
        {
            if (operation.Declared && ex is JsonException
                && !string.Equals(mediaType, Infrastructure.KoanWebConstants.ContentTypes.ApplicationJsonPatch, StringComparison.OrdinalIgnoreCase))
                return this.Refused(EntityOperation.NotOneObject);
            return this.Refused(Reason.Invalid($"Invalid PATCH body for content type '{mediaType}': {ex.Message}"));
        }

        if (Admit(words) is { } refused) return refused;
        var (found, key) = await Keyed(id, ct);
        if (!found || key is null) return this.Refused(Reason.Absent(Answers.Nothing));

        if (payloadId is not null && payloadId.GetValueKind() != JsonValueKind.Null)
        {
            object? stated;
            try { stated = payloadId.Deserialize(EntityShape<TEntity>.Current.KeyType, jsonOptions); }
            catch (Exception ex) { return this.Refused(Reason.Invalid($"Invalid PATCH body for content type '{mediaType}': {ex.Message}")); }
            if (stated is not null && !Equals(stated, key))
                return new Problem(
                    StatusCodes.Status400BadRequest,
                    "Route id does not match payload id.",
                    KoanWebConstants.Codes.Patch.IdMismatch,
                    new Dictionary<string, string[]> { ["id"] = ["Route id does not match payload id."] }).ToResult();
        }

        return await PatchNormalized(key, patch, kind, ct, writes, expectedVersion);
    }

    [NonAction]
    public virtual async Task<IActionResult> ExecuteStateTransition([FromRoute] string id, CancellationToken ct)
    {
        var verb = ControllerContext?.ActionDescriptor?.Properties.TryGetValue(
                EntityStateTransitionConvention.VerbPropertyKey, out var propVerb) == true
            ? propVerb as string
            : null;
        verb ??= HttpContext?.GetEndpoint()?.Metadata.GetMetadata<StateTransitionMetadata>()?.Verb;

        if (string.IsNullOrWhiteSpace(verb))
        {
            return this.Refused(Reason.Invalid("verb", "State transition verb metadata is missing."));
        }

        if (Admit() is { } refused) return refused;
        if (!TryReadIfMatch(out var expectedVersion, out var ifMatchFailure)) return ifMatchFailure!;
        var (found, key) = await Keyed(id, ct);
        if (!found || key is null) return this.Refused(Reason.Absent(Answers.Nothing));

        JsonObject? body = null;
        if (HttpContext!.Request.ContentLength is not 0)
        {
            Microsoft.AspNetCore.Http.HttpRequestRewindExtensions.EnableBuffering(HttpContext.Request);
            string raw;
            using (var reader = new System.IO.StreamReader(HttpContext.Request.Body, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true))
            {
                raw = await reader.ReadToEndAsync(ct);
                if (HttpContext.Request.Body.CanSeek) HttpContext.Request.Body.Position = 0;
            }

            if (!string.IsNullOrWhiteSpace(raw))
            {
                try
                {
                    if (JsonNode.Parse(raw) is not JsonObject parsed)
                        return this.Refused(Reason.Invalid("Request body must be a JSON object."));
                    body = parsed;
                }
                catch (JsonException ex)
                {
                    return this.Refused(Reason.Invalid($"Invalid request body: {ex.Message}"));
                }
            }
        }

        var options = BuildOptions();
        var context = CreateRequestContext(options, ct);
        var query = HttpContext.Request.Query;
        var set = query.TryGetValue(KoanWebConstants.Query.Set, out var setVal) ? setVal.ToString() : null;
        using var _ = EntityContext.With(partition: string.IsNullOrWhiteSpace(set) ? null : set);

        var request = new EntityTransitionRequest<TEntity>
        {
            Context = context,
            Id = key,
            Verb = verb,
            Body = body,
            Set = set,
            Accept = HttpContext.Request.Headers["Accept"].ToString(),
            ExpectedVersion = expectedVersion
        };

        var result = await EndpointService.Transition(request);
        ApplyResponseMetadata(result);
        if (result.IsShortCircuited) return ResolveShortCircuit(result);
        return Answered(result, created: false);
    }

    private async Task<IActionResult> PatchNormalized(object id, object? patch, EntityPatchKind kind, CancellationToken ct,
        IReadOnlyCollection<string>? writes, object? expectedVersion)
    {
        var options = BuildOptions();
        var context = CreateRequestContext(options, ct);
        var query = HttpContext.Request.Query;
        var set = query.TryGetValue(Koan.Web.Infrastructure.KoanWebConstants.Query.Set, out var setVal) ? setVal.ToString() : null;
        using var _ = EntityContext.With(partition: string.IsNullOrWhiteSpace(set) ? null : set);

        var request = new EntityPatchRequest<TEntity>
        {
            Context = context,
            Id = id,
            Patch = patch,
            Kind = kind,
            Set = set,
            Accept = HttpContext.Request.Headers["Accept"].ToString(),
            Options = TryBuildPatchOptionsOverride(query) ?? BuildPatchOptions(),
            Writes = writes,
            ExpectedVersion = expectedVersion
        };

        var result = await EndpointService.Patch(request);
        ApplyResponseMetadata(result);
        if (result.IsShortCircuited) return ResolveShortCircuit(result);
        return Answered(result, created: false);
    }

    private Koan.Data.Abstractions.Instructions.PatchOptions BuildPatchOptions()
    {
        var opts = HttpContext?.RequestServices?.GetService(typeof(IOptions<Koan.Web.Options.KoanWebOptions>)) as IOptions<Koan.Web.Options.KoanWebOptions>;
        var mergePolicy = opts?.Value.MergePatchNullsForNonNullable ?? Koan.Data.Abstractions.Instructions.MergePatchNullPolicy.SetDefault;
        var partialPolicy = opts?.Value.PartialJsonNulls ?? Koan.Data.Abstractions.Instructions.PartialJsonNullPolicy.SetNull;
        return new Koan.Data.Abstractions.Instructions.PatchOptions(mergePolicy, partialPolicy, Koan.Data.Abstractions.Instructions.ArrayBehavior.Replace);
    }

    private Koan.Data.Abstractions.Instructions.PatchOptions? TryBuildPatchOptionsOverride(Microsoft.AspNetCore.Http.IQueryCollection query)
    {
        Koan.Data.Abstractions.Instructions.MergePatchNullPolicy? merge = null;
        Koan.Data.Abstractions.Instructions.PartialJsonNullPolicy? partial = null;

        if (query.TryGetValue(Koan.Web.Infrastructure.KoanWebConstants.Query.Nulls, out var global))
        {
            var val = global.ToString().Trim().ToLowerInvariant();
            switch (val)
            {
                case "default":
                    merge = Koan.Data.Abstractions.Instructions.MergePatchNullPolicy.SetDefault;
                    break;
                case "reject":
                    merge = Koan.Data.Abstractions.Instructions.MergePatchNullPolicy.Reject;
                    partial = Koan.Data.Abstractions.Instructions.PartialJsonNullPolicy.Reject;
                    break;
                case "null":
                    partial = Koan.Data.Abstractions.Instructions.PartialJsonNullPolicy.SetNull;
                    break;
                case "ignore":
                    partial = Koan.Data.Abstractions.Instructions.PartialJsonNullPolicy.Ignore;
                    break;
            }
        }

        if (query.TryGetValue(Koan.Web.Infrastructure.KoanWebConstants.Query.MergeNulls, out var mergeStr))
        {
            var val = mergeStr.ToString().Trim().ToLowerInvariant();
            merge = val == "reject"
                ? Koan.Data.Abstractions.Instructions.MergePatchNullPolicy.Reject
                : Koan.Data.Abstractions.Instructions.MergePatchNullPolicy.SetDefault;
        }

        if (query.TryGetValue(Koan.Web.Infrastructure.KoanWebConstants.Query.PartialNulls, out var partialStr))
        {
            var val = partialStr.ToString().Trim().ToLowerInvariant();
            partial = val switch
            {
                "ignore" => Koan.Data.Abstractions.Instructions.PartialJsonNullPolicy.Ignore,
                "reject" => Koan.Data.Abstractions.Instructions.PartialJsonNullPolicy.Reject,
                _ => Koan.Data.Abstractions.Instructions.PartialJsonNullPolicy.SetNull
            };
        }

        if (merge is null && partial is null) return null;
        var defaults = BuildPatchOptions();
        return new Koan.Data.Abstractions.Instructions.PatchOptions(
            merge ?? defaults.MergeNulls,
            partial ?? defaults.PartialNulls,
            defaults.Arrays);
    }
}

/// <summary>
/// Tier 3: Bulk entity surface (adds <c>POST "bulk"</c>, <c>DELETE "bulk"</c>, <c>DELETE ""</c>, <c>DELETE "all"</c>).
/// </summary>
public abstract class EntityBulkController<TEntity> : EntityWriteController<TEntity>
    where TEntity : class, IEntity
{
    protected EntityBulkController()
    {
    }

    protected EntityBulkController(IEntityEndpointService<TEntity> endpointService) : base(endpointService)
    {
    }

    [HttpPost("bulk")]
    public virtual async Task<IActionResult> UpsertMany([FromBody][ValidateNever] IEnumerable<TEntity> models, CancellationToken ct)
    {
        if (models is null) return this.Refused(Reason.Invalid("Request body is required."));
        if (Admit() is { } refused) return refused;
        var list = models.ToList();
        var options = BuildOptions();
        var context = CreateRequestContext(options, ct);
        var query = HttpContext.Request.Query;
        var request = new EntityUpsertManyRequest<TEntity>
        {
            Context = context,
            Models = list,
            Set = query.TryGetValue("set", out var setVal) ? setVal.ToString() : null
        };
        var result = await EndpointService.UpsertMany(request);
        ApplyResponseMetadata(result);
        if (result.IsShortCircuited) return ResolveShortCircuit(result);
        return PrepareResponse(result.Payload);
    }

    [HttpDelete("bulk")]
    public virtual async Task<IActionResult> DeleteMany([FromBody] IEnumerable<object>? ids, CancellationToken ct)
    {
        if (Admit() is { } refused) return refused;
        var parsedIds = new List<object>();
        if (ids is not null)
        {
            foreach (var item in ids)
            {
                var raw = item switch
                {
                    JsonElement element => element.ValueKind == JsonValueKind.String ? element.GetString() : element.GetRawText(),
                    string s => s,
                    null => null,
                    _ => Convert.ToString(item, CultureInfo.InvariantCulture)
                };
                if (!EntityShape<TEntity>.Current.TryParseKey(raw, out var typedKey) || typedKey is null)
                    return this.Refused(Reason.Invalid("ids", $"Invalid identifier '{raw}'."));
                parsedIds.Add(typedKey);
            }
        }

        var options = BuildOptions();
        var context = CreateRequestContext(options, ct);
        var query = HttpContext.Request.Query;
        var request = new EntityDeleteManyRequest
        {
            Context = context,
            Ids = parsedIds,
            Set = query.TryGetValue("set", out var setVal) ? setVal.ToString() : null
        };
        var result = await EndpointService.DeleteMany(request);
        ApplyResponseMetadata(result);
        if (result.IsShortCircuited) return ResolveShortCircuit(result);
        return PrepareResponse(result.Payload);
    }

    [HttpDelete("")]
    public virtual async Task<IActionResult> DeleteByQuery([FromQuery] string? q, CancellationToken ct)
    {
        if (Admit() is { } refused) return refused;
        if (string.IsNullOrWhiteSpace(q)) return this.Refused(Reason.Invalid("q", "Query parameter 'q' is required."));
        var options = BuildOptions();
        var context = CreateRequestContext(options, ct);
        var query = HttpContext.Request.Query;
        var request = new EntityDeleteByQueryRequest
        {
            Context = context,
            Query = q!,
            Set = query.TryGetValue("set", out var setVal) ? setVal.ToString() : null
        };
        var result = await EndpointService.DeleteByQuery(request);
        ApplyResponseMetadata(result);
        if (result.IsShortCircuited) return ResolveShortCircuit(result);
        return PrepareResponse(result.Payload);
    }

    [HttpDelete("all")]
    public virtual async Task<IActionResult> DeleteAll(CancellationToken ct)
    {
        if (Admit() is { } refused) return refused;
        var options = BuildOptions();
        var context = CreateRequestContext(options, ct);
        var query = HttpContext.Request.Query;
        var request = new EntityDeleteAllRequest
        {
            Context = context,
            Set = query.TryGetValue("set", out var setVal) ? setVal.ToString() : null
        };
        var result = await EndpointService.DeleteAll(request);
        ApplyResponseMetadata(result);
        if (result.IsShortCircuited) return ResolveShortCircuit(result);
        return PrepareResponse(result.Payload);
    }
}

/// <summary>
/// Tier 4: Full convention entity controller (reads, single-entity writes, and bulk operations).
/// </summary>
public abstract class EntityController<TEntity> : EntityBulkController<TEntity>
    where TEntity : class, IEntity
{
    protected EntityController()
    {
    }

    protected EntityController(IEntityEndpointService<TEntity> endpointService) : base(endpointService)
    {
    }
}
