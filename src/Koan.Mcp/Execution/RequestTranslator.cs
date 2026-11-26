using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Koan.Core.Json;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Instructions;
using Koan.Web.Attributes;
using Koan.Web.Authorization;
using Koan.Web.Endpoints;
using Koan.Web.Hooks;
using Koan.Web.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Mcp.Execution;

public sealed class RequestTranslator
{
    public async Task<RequestTranslation> Translate(
        IServiceProvider services,
        McpEntityRegistration registration,
        McpToolDefinition tool,
        JsonObject? arguments,
        CancellationToken cancellationToken,
        ClaimsPrincipal? user = null)
    {
        if (services is null) throw new ArgumentNullException(nameof(services));
        if (registration is null) throw new ArgumentNullException(nameof(registration));
        if (tool is null) throw new ArgumentNullException(nameof(tool));

        var args = arguments ?? new JsonObject();
        var builder = services.GetRequiredService<EntityRequestContextBuilder>();
        var context = BuildContext(builder, registration.EntityType, args, cancellationToken, user);
        var fields = await McpJson.Prepare(registration.EntityType, context.Services, context.User, cancellationToken).ConfigureAwait(false);
        context.BindFieldAccess(fields);
        foreach (var sort in context.Options.Sort) fields.DemandReadPath(sort.Path.DotPath);
        if (tool.Operation is EntityEndpointOperationKind.Collection or EntityEndpointOperationKind.Query)
            fields.DemandFilter(JsonFilterParser.Parse(registration.EntityType, ReadString(args, "filter")));
        if (tool.Operation == EntityEndpointOperationKind.DeleteByQuery)
            fields.DemandFilter(JsonFilterParser.Parse(registration.EntityType, ReadString(args, "query")));

        return tool.Operation switch
        {
            EntityEndpointOperationKind.Collection => new RequestTranslation(
                nameof(IEntityEndpointService<object, object>.GetCollection),
                BuildCollectionRequest(context, args)),
            EntityEndpointOperationKind.Query => new RequestTranslation(
                nameof(IEntityEndpointService<object, object>.Query),
                BuildQueryRequest(context, args)),
            EntityEndpointOperationKind.GetNew => new RequestTranslation(
                nameof(IEntityEndpointService<object, object>.GetNew),
                new EntityGetNewRequest
                {
                    Context = context,
                    Accept = ReadString(args, "accept")
                }),
            EntityEndpointOperationKind.GetById => new RequestTranslation(
                nameof(IEntityEndpointService<object, object>.GetById),
                BuildGetByIdRequest(registration, context, args)),
            EntityEndpointOperationKind.Upsert => new RequestTranslation(
                nameof(IEntityEndpointService<object, object>.Upsert),
                BuildUpsertRequest(registration, context, args, fields)),
            EntityEndpointOperationKind.UpsertMany => new RequestTranslation(
                nameof(IEntityEndpointService<object, object>.UpsertMany),
                BuildUpsertManyRequest(registration, context, args, fields)),
            EntityEndpointOperationKind.Delete => new RequestTranslation(
                nameof(IEntityEndpointService<object, object>.Delete),
                BuildDeleteRequest(registration, context, args)),
            EntityEndpointOperationKind.DeleteMany => new RequestTranslation(
                nameof(IEntityEndpointService<object, object>.DeleteMany),
                BuildDeleteManyRequest(registration, context, args)),
            EntityEndpointOperationKind.DeleteByQuery => new RequestTranslation(
                nameof(IEntityEndpointService<object, object>.DeleteByQuery),
                BuildDeleteByQueryRequest(context, args)),
            EntityEndpointOperationKind.DeleteAll => new RequestTranslation(
                nameof(IEntityEndpointService<object, object>.DeleteAll),
                new EntityDeleteAllRequest
                {
                    Context = context,
                    Set = Partition(args),
                    DryRun = ReadBool(args, McpDryRun.ArgumentName) ?? false
                }),
            EntityEndpointOperationKind.Patch => new RequestTranslation(
                nameof(IEntityEndpointService<object, object>.Patch),
                BuildPatchRequest(registration, context, args, fields)),
            _ => throw new JsonException($"Operation '{tool.Operation}' is not supported.")
        };
    }

    private static EntityCollectionRequest BuildCollectionRequest(EntityRequestContext context, JsonObject args)
    {
        // WEB-0076: the configured bounds (Koan:Web:Pagination), as REST resolves them. A page, a page size or
        // forcePagination pages the read; the shared endpoint clamps it to the policy.
        var policy = PaginationPolicy.Resolve(context.Services, null);
        var paged = (ReadBool(args, "forcePagination") ?? false) || TryGet(args, "page") is not null || TryGet(args, "pageSize") is not null;
        if (paged && TryGet(args, "pageSize") is null) context.Options.PageSize = policy.DefaultSize;
        return new EntityCollectionRequest
        {
            Context = context,
            FilterJson = ReadString(args, "filter"),
            Set = Partition(args),
            IgnoreCase = ReadBool(args, "ignoreCase") ?? false,
            With = ReadString(args, "with"),
            Shape = ReadString(args, "shape"),
            ForcePagination = paged,
            ApplyPagination = paged,
            PaginationRequested = paged,
            ClientRequestedAll = false,
            Policy = policy,
            IncludeTotalCount = paged && policy.IncludeCount,
            AbsoluteMaxRecords = policy.AbsoluteMaxRecords,
            Accept = ReadString(args, "accept"),
            BasePath = ReadString(args, "basePath"),
            QueryParameters = BuildQueryParameters(args)
        };
    }

    private static EntityQueryRequest BuildQueryRequest(EntityRequestContext context, JsonObject args)
    {
        return new EntityQueryRequest
        {
            Context = context,
            FilterJson = ReadString(args, "filter"),
            Set = Partition(args),
            IgnoreCase = ReadBool(args, "ignoreCase") ?? false,
            Accept = ReadString(args, "accept"),
            Policy = PaginationPolicy.Resolve(context.Services, null)
        };
    }

    private object BuildGetByIdRequest(McpEntityRegistration registration, EntityRequestContext context, JsonObject args)
    {
        var requestType = typeof(EntityGetByIdRequest<>).MakeGenericType(registration.KeyType);
        var request = Activator.CreateInstance(requestType)!;
        SetProperty(request, nameof(EntityGetByIdRequest<object>.Context), context);
        var idNode = TryGet(args, "id") ?? throw new JsonException("Missing required 'id' parameter.");
        SetProperty(request, nameof(EntityGetByIdRequest<object>.Id), ConvertValue(idNode, registration.KeyType));
        SetProperty(request, nameof(EntityGetByIdRequest<object>.Set), Partition(args));
        SetProperty(request, nameof(EntityGetByIdRequest<object>.With), ReadString(args, "with"));
        SetProperty(request, nameof(EntityGetByIdRequest<object>.Accept), ReadString(args, "accept"));
        return request;
    }

    private object BuildUpsertRequest(McpEntityRegistration registration, EntityRequestContext context, JsonObject args, FieldAccess fields)
    {
        var requestType = typeof(EntityUpsertRequest<,>).MakeGenericType(registration.EntityType, registration.KeyType);
        var request = Activator.CreateInstance(requestType)!;
        SetProperty(request, nameof(EntityUpsertRequest<object, object>.Context), context);
        var modelNode = TryGet(args, "model") ?? throw new JsonException("Missing required 'model' payload.");
        fields.DemandReplacement();
        SetProperty(request, nameof(EntityUpsertRequest<object, object>.Model), ConvertEntity(modelNode, registration.EntityType, fields));
        SetProperty(request, nameof(EntityUpsertRequest<object, object>.Set), Partition(args));
        SetProperty(request, nameof(EntityUpsertRequest<object, object>.Accept), ReadString(args, "accept"));
        SetProperty(request, nameof(EntityUpsertRequest<object, object>.DryRun), ReadBool(args, McpDryRun.ArgumentName) ?? false);
        return request;
    }

    private object BuildUpsertManyRequest(McpEntityRegistration registration, EntityRequestContext context, JsonObject args, FieldAccess fields)
    {
        var requestType = typeof(EntityUpsertManyRequest<>).MakeGenericType(registration.EntityType);
        var request = Activator.CreateInstance(requestType)!;
        SetProperty(request, nameof(EntityUpsertManyRequest<object>.Context), context);
        var modelsNode = TryGet(args, "models") ?? throw new JsonException("Missing required 'models' payload.");
        fields.DemandReplacement();
        SetProperty(request, nameof(EntityUpsertManyRequest<object>.Models), ConvertEntityCollection(modelsNode, registration.EntityType, fields));
        SetProperty(request, nameof(EntityUpsertManyRequest<object>.Set), Partition(args));
        SetProperty(request, nameof(EntityUpsertManyRequest<object>.DryRun), ReadBool(args, McpDryRun.ArgumentName) ?? false);
        return request;
    }

    private object BuildDeleteRequest(McpEntityRegistration registration, EntityRequestContext context, JsonObject args)
    {
        var requestType = typeof(EntityDeleteRequest<>).MakeGenericType(registration.KeyType);
        var request = Activator.CreateInstance(requestType)!;
        SetProperty(request, nameof(EntityDeleteRequest<object>.Context), context);
        var idNode = TryGet(args, "id") ?? throw new JsonException("Missing required 'id' parameter.");
        SetProperty(request, nameof(EntityDeleteRequest<object>.Id), ConvertValue(idNode, registration.KeyType));
        SetProperty(request, nameof(EntityDeleteRequest<object>.Set), Partition(args));
        SetProperty(request, nameof(EntityDeleteRequest<object>.Accept), ReadString(args, "accept"));
        SetProperty(request, nameof(EntityDeleteRequest<object>.DryRun), ReadBool(args, McpDryRun.ArgumentName) ?? false);
        return request;
    }

    private object BuildDeleteManyRequest(McpEntityRegistration registration, EntityRequestContext context, JsonObject args)
    {
        var requestType = typeof(EntityDeleteManyRequest<>).MakeGenericType(registration.KeyType);
        var request = Activator.CreateInstance(requestType)!;
        SetProperty(request, nameof(EntityDeleteManyRequest<object>.Context), context);
        var idsNode = TryGet(args, "ids") ?? throw new JsonException("Missing required 'ids' collection.");
        SetProperty(request, nameof(EntityDeleteManyRequest<object>.Ids), ConvertKeyCollection(idsNode, registration.KeyType));
        SetProperty(request, nameof(EntityDeleteManyRequest<object>.Set), Partition(args));
        SetProperty(request, nameof(EntityDeleteManyRequest<object>.DryRun), ReadBool(args, McpDryRun.ArgumentName) ?? false);
        return request;
    }

    private static EntityDeleteByQueryRequest BuildDeleteByQueryRequest(EntityRequestContext context, JsonObject args)
    {
        var query = ReadString(args, "query");
        if (string.IsNullOrWhiteSpace(query))
        {
            throw new JsonException("Missing required 'query' parameter.");
        }

        return new EntityDeleteByQueryRequest
        {
            Context = context,
            Query = query!,
            Set = Partition(args),
            DryRun = ReadBool(args, McpDryRun.ArgumentName) ?? false
        };
    }

    private object BuildPatchRequest(McpEntityRegistration registration, EntityRequestContext context, JsonObject args, FieldAccess fields)
    {
        var requestType = typeof(EntityPatchRequest<,>).MakeGenericType(registration.EntityType, registration.KeyType);
        var request = Activator.CreateInstance(requestType)!;
        SetProperty(request, nameof(EntityPatchRequest<object, object>.Context), context);
        var idNode = TryGet(args, "id") ?? throw new JsonException("Missing required 'id' parameter.");
        var id = ConvertValue(idNode, registration.KeyType);
        SetProperty(request, nameof(EntityPatchRequest<object, object>.Id), id);
        var patchNode = TryGet(args, "patch") ?? throw new JsonException("Missing required 'patch' payload.");
        if (patchNode is not JsonArray patchArray) throw new JsonException("Expected a JSON Patch operations array.");
        var ops = patchArray.Deserialize<PatchOp[]>(KoanJson.WireOptions)
            ?? throw new JsonException("Unable to read JSON Patch operations.");
        if (ops.Any(op => op is null || string.IsNullOrWhiteSpace(op.Op) || op.Path is null))
            throw new JsonException("Unable to read JSON Patch operations.");
        fields.DemandPatch(ops);
        var set = Partition(args);
        SetProperty(request, nameof(EntityPatchRequest<object, object>.Patch), BuildPatchPayload(registration.KeyType, id, set, ops));
        SetProperty(request, nameof(EntityPatchRequest<object, object>.Set), set);
        SetProperty(request, nameof(EntityPatchRequest<object, object>.Accept), ReadString(args, "accept"));
        SetProperty(request, nameof(EntityPatchRequest<object, object>.DryRun), ReadBool(args, McpDryRun.ArgumentName) ?? false);
        return request;
    }

    private static object BuildPatchPayload(Type keyType, object id, string? set, IReadOnlyList<PatchOp> ops)
    {
        var payloadType = typeof(PatchPayload<>).MakeGenericType(keyType);
        var ctor = payloadType.GetConstructors().Single(c => c.GetParameters().Length == 6);
        return ctor.Invoke([id, set, null, "json-patch", ops, null]);
    }

    private static EntityRequestContext BuildContext(EntityRequestContextBuilder builder, Type entityType, JsonObject args, CancellationToken cancellationToken, ClaimsPrincipal? user)
    {
        var options = new QueryOptions();

        // Untrusted request text, carried only so the application's request-options hooks can give it a meaning. This
        // edge never sets EntityCollectionRequest.AllowRawQuery, so whatever q is left when the shared endpoint
        // executes the read is refused, never run as a provider query (WEB-0074). It is not advertised in the schema.
        var q = ReadString(args, "q");
        if (!string.IsNullOrWhiteSpace(q)) options.Q = q;

        var page = ReadInt(args, "page");
        if (page.HasValue && page.Value > 0) options.Page = page.Value;

        var pageSize = ReadInt(args, "pageSize");
        if (pageSize.HasValue && pageSize.Value > 0) options.PageSize = pageSize.Value;

        var shape = ReadString(args, "shape");
        if (!string.IsNullOrWhiteSpace(shape)) options.Shape = shape!;

        var view = ReadString(args, "view");
        if (!string.IsNullOrWhiteSpace(view)) options.View = view;

        var sort = ReadString(args, "sort");
        if (!string.IsNullOrWhiteSpace(sort))
        {
            // Accept the canonical URL grammar (comma-separated, +/- prefixes) — same as ?sort= on HTTP.
            options.Sort.AddRange(Koan.Data.Core.Sorting.SortSpecParser.ParseStrict(entityType, sort));
        }

        if (TryGet(args, "extras") is JsonObject extrasObj)
        {
            foreach (var kv in extrasObj)
            {
                if (McpJson.TryGetStrictString(kv.Value, out var str))
                    options.Extras[kv.Key] = str ?? "";
                else if (kv.Value is not null && kv.Value.GetValueKind() != JsonValueKind.Null)
                    options.Extras[kv.Key] = McpJson.ToCompactJson(kv.Value);
            }
        }

        // SEC-0004 Phase 3.3: thread the MCP caller's principal (null = anonymous) into EntityRequestContext.User,
        // so the data-layer gate / constrain / projection evaluate against the real caller instead of anonymous.
        var context = builder.Build(options, cancellationToken, httpContext: null, user: user);

        // SEC-0004 (§C) — the MCP edge opts into the per-row capability projection BY DEFAULT: agents need the
        // `can:[]` manifest to plan, and MCP carries structured metadata natively. REST opts in per request
        // (?access=true). The endpoint computes the manifest once and stashes it for the ResponseTranslator.
        context.Items[Koan.Web.Authorization.AccessProjection.RequestKey] = true;

        // AN9 — the pin: accept a client-supplied correlation id as an opaque, untrusted, authority-free
        // label (mint a time-ordered GUIDv7 when absent). It is threaded into the request for audit
        // stitching only; it gates NOTHING (continuity ≠ authority — see McpCorrelation).
        var correlationId = ReadString(args, McpCorrelation.ArgumentName);
        context.Items[McpCorrelation.ItemsKey] = string.IsNullOrWhiteSpace(correlationId)
            ? Koan.Core.StringId.New()
            : correlationId;

        return context;
    }

    private static JsonNode? TryGet(JsonObject args, string property)
        => McpJson.TryGet(args, property);

    /// <summary>The partition a tool call names, read as every entity tool reads it, so the partition rule judges the one the call reaches.</summary>
    internal static string? Partition(JsonObject? args) => args is null ? null : ReadString(args, KoanWebConstants.Query.Set);

    private static string? ReadString(JsonObject args, string property)
        => McpJson.AsString(TryGet(args, property));

    private static bool? ReadBool(JsonObject args, string property)
        => McpJson.TryGetBool(TryGet(args, property), out var value) ? value : null;

    private static int? ReadInt(JsonObject args, string property)
        => McpJson.TryGetInt32(TryGet(args, property), out var value) ? value : null;

    private static IReadOnlyDictionary<string, string?> BuildQueryParameters(JsonObject args)
    {
        if (TryGet(args, "extras") is not JsonObject extras)
        {
            return new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        }

        var dict = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var prop in extras)
        {
            if (McpJson.TryGetStrictString(prop.Value, out var str)) dict[prop.Key] = str;
            else if (prop.Value is not null && prop.Value.GetValueKind() != JsonValueKind.Null) dict[prop.Key] = McpJson.ToCompactJson(prop.Value);
        }

        return dict;
    }

    private static void SetProperty(object target, string propertyName, object? value)
    {
        var property = target.GetType().GetProperty(propertyName);
        property?.SetValue(target, value);
    }

    private static object ConvertValue(JsonNode node, Type targetType)
    {
        if (targetType == typeof(string))
            return McpJson.TryGetStrictString(node, out var str) ? (str ?? "") : McpJson.ToCompactJson(node);

        if (targetType.IsEnum)
        {
            var enumText = McpJson.AsString(node);
            if (string.IsNullOrWhiteSpace(enumText))
                throw new JsonException($"Enum value missing for target type {targetType.Name}.");
            try
            {
                return node.Deserialize(targetType, KoanJson.WireOptions)
                    ?? throw new JsonException($"Unable to parse enum value '{enumText}' for {targetType.Name}.");
            }
            catch (Exception ex) when (ex is not JsonException)
            {
                throw new JsonException($"Unable to parse enum value '{enumText}' for {targetType.Name}: {ex.Message}", ex);
            }
        }

        if (targetType == typeof(Guid))
        {
            var text = McpJson.AsString(node);
            if (string.IsNullOrWhiteSpace(text))
                throw new JsonException("Guid value missing or empty.");
            if (!Guid.TryParse(text, out var g))
                throw new JsonException($"Invalid Guid value '{text}'.");
            return g;
        }
        try { return node.Deserialize(targetType, KoanJson.WireOptions) ?? throw new JsonException($"Unable to convert value to {targetType.Name}."); }
        catch (Exception ex) when (ex is not JsonException) { throw new JsonException($"Unable to convert value to {targetType.Name}: {ex.Message}", ex); }
    }

    private static object ConvertEntity(JsonNode node, Type entityType, FieldAccess fields)
    {
        try { return node.Deserialize(entityType, McpJson.CreateApplicationOptions(fields)) ?? throw new JsonException($"Unable to deserialize payload as {entityType.Name}."); }
        catch (Exception ex) when (ex is not JsonException) { throw new JsonException($"Unable to deserialize payload as {entityType.Name}: {ex.Message}", ex); }
    }

    private static object ConvertEntityCollection(JsonNode node, Type entityType, FieldAccess fields)
    {
        var listType = typeof(List<>).MakeGenericType(entityType);
        try { return node.Deserialize(listType, McpJson.CreateApplicationOptions(fields)) ?? throw new JsonException($"Unable to deserialize collection payload as {entityType.Name} list."); }
        catch (Exception ex) when (ex is not JsonException) { throw new JsonException($"Unable to deserialize collection payload as {entityType.Name} list: {ex.Message}", ex); }
    }

    private static object ConvertKeyCollection(JsonNode node, Type keyType)
    {
        if (node is not JsonArray array)
        {
            throw new JsonException("Expected an array of identifiers.");
        }

        var listType = typeof(List<>).MakeGenericType(keyType);
        var list = (IList)Activator.CreateInstance(listType)!;
        foreach (var item in array)
        {
            if (item is null)
            {
                throw new JsonException("Identifier array contains null entry.");
            }

            list.Add(ConvertValue(item, keyType));
        }

        return list;
    }
}

public sealed record RequestTranslation(string MethodName, object Request);
