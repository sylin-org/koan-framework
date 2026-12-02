using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Koan.Core.Json;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Core.Commands;
using Koan.Web.Attributes;
using Koan.Web.Authorization;
using Koan.Web.Controllers;
using Koan.Web.Endpoints;
using Koan.Web.Hooks;
using Koan.Web.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Mcp.Execution;

internal sealed class McpRefusalException(Reason reason) : Exception(reason.Text)
{
    public Reason Reason { get; } = reason;
}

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
                nameof(IEntityEndpointService<object>.GetCollection),
                BuildCollectionRequest(context, args)),
            EntityEndpointOperationKind.Query => new RequestTranslation(
                nameof(IEntityEndpointService<object>.Query),
                BuildQueryRequest(context, args)),
            EntityEndpointOperationKind.GetNew => new RequestTranslation(
                nameof(IEntityEndpointService<object>.GetNew),
                new EntityGetNewRequest
                {
                    Context = context,
                    Accept = ReadString(args, "accept")
                }),
            EntityEndpointOperationKind.GetById => new RequestTranslation(
                nameof(IEntityEndpointService<object>.GetById),
                BuildGetByIdRequest(registration, context, args)),
            EntityEndpointOperationKind.Upsert => new RequestTranslation(
                nameof(IEntityEndpointService<object>.Upsert),
                BuildUpsertRequest(registration, tool, context, args, fields)),
            EntityEndpointOperationKind.UpsertMany => new RequestTranslation(
                nameof(IEntityEndpointService<object>.UpsertMany),
                BuildUpsertManyRequest(registration, tool, context, args, fields)),
            EntityEndpointOperationKind.Delete => new RequestTranslation(
                nameof(IEntityEndpointService<object>.Delete),
                BuildDeleteRequest(registration, context, args)),
            EntityEndpointOperationKind.DeleteMany => new RequestTranslation(
                nameof(IEntityEndpointService<object>.DeleteMany),
                BuildDeleteManyRequest(registration, context, args)),
            EntityEndpointOperationKind.DeleteByQuery => new RequestTranslation(
                nameof(IEntityEndpointService<object>.DeleteByQuery),
                BuildDeleteByQueryRequest(context, args)),
            EntityEndpointOperationKind.DeleteAll => new RequestTranslation(
                nameof(IEntityEndpointService<object>.DeleteAll),
                new EntityDeleteAllRequest
                {
                    Context = context,
                    Set = Partition(args),
                    DryRun = ReadBool(args, McpDryRun.ArgumentName) ?? false
                }),
            EntityEndpointOperationKind.Patch => new RequestTranslation(
                nameof(IEntityEndpointService<object>.Patch),
                BuildPatchRequest(registration, tool, context, args, fields)),
            EntityEndpointOperationKind.Transition => new RequestTranslation(
                nameof(IEntityEndpointService<object>.Transition),
                BuildTransitionRequest(registration, tool, context, args)),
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

    private static EntityGetByIdRequest BuildGetByIdRequest(McpEntityRegistration registration, EntityRequestContext context, JsonObject args)
    {
        var idNode = TryGet(args, "id") ?? throw new JsonException("Missing required 'id' parameter.");
        return new EntityGetByIdRequest
        {
            Context = context,
            Id = ConvertValue(idNode, registration.KeyType),
            Set = Partition(args),
            With = ReadString(args, "with"),
            Accept = ReadString(args, "accept")
        };
    }

    private static object BuildUpsertRequest(
        McpEntityRegistration registration,
        McpToolDefinition tool,
        EntityRequestContext context,
        JsonObject args,
        FieldAccess fields)
    {
        var requestType = typeof(EntityUpsertRequest<>).MakeGenericType(registration.EntityType);
        var request = Activator.CreateInstance(requestType)!;
        SetProperty(request, nameof(EntityUpsertRequest<object>.Context), context);
        var modelNode = TryGet(args, "model") ?? throw new JsonException("Missing required 'model' payload.");

        IReadOnlyCollection<string>? writes = null;
        if (tool.ControllerOperation?.Writes is not null)
        {
            if (modelNode is not JsonObject modelObj)
                throw new McpRefusalException(Reason.Invalid("A write is one JSON object of the members it writes."));
            writes = ValidateWrittenMembers(tool.ControllerOperation, modelObj.Select(kv => kv.Key), checkRequired: true, modelObj);
            foreach (var member in writes) fields.DemandWritePath(member);
        }
        else
        {
            fields.DemandReplacement();
        }

        SetProperty(request, nameof(EntityUpsertRequest<object>.Model), ConvertEntity(modelNode, registration.EntityType, fields));
        SetProperty(request, nameof(EntityUpsertRequest<object>.Set), Partition(args));
        SetProperty(request, nameof(EntityUpsertRequest<object>.Accept), ReadString(args, "accept"));
        SetProperty(request, nameof(EntityUpsertRequest<object>.DryRun), ReadBool(args, McpDryRun.ArgumentName) ?? false);
        SetProperty(request, nameof(EntityUpsertRequest<object>.Insert), tool.ControllerOperation?.Declared == true);
        SetProperty(request, nameof(EntityUpsertRequest<object>.Writes), writes);
        return request;
    }

    private static object BuildUpsertManyRequest(
        McpEntityRegistration registration,
        McpToolDefinition tool,
        EntityRequestContext context,
        JsonObject args,
        FieldAccess fields)
    {
        var requestType = typeof(EntityUpsertManyRequest<>).MakeGenericType(registration.EntityType);
        var request = Activator.CreateInstance(requestType)!;
        SetProperty(request, nameof(EntityUpsertManyRequest<object>.Context), context);
        var modelsNode = TryGet(args, "models") ?? throw new JsonException("Missing required 'models' payload.");

        if (tool.ControllerOperation?.Writes is not null && modelsNode is JsonArray arr)
        {
            foreach (var item in arr)
            {
                if (item is not JsonObject itemObj)
                    throw new McpRefusalException(Reason.Invalid("A write is one JSON object of the members it writes."));
                var itemWrites = ValidateWrittenMembers(tool.ControllerOperation, itemObj.Select(kv => kv.Key), checkRequired: true, itemObj);
                foreach (var member in itemWrites) fields.DemandWritePath(member);
            }
        }
        else
        {
            fields.DemandReplacement();
        }

        SetProperty(request, nameof(EntityUpsertManyRequest<object>.Models), ConvertEntityCollection(modelsNode, registration.EntityType, fields));
        SetProperty(request, nameof(EntityUpsertManyRequest<object>.Set), Partition(args));
        SetProperty(request, nameof(EntityUpsertManyRequest<object>.DryRun), ReadBool(args, McpDryRun.ArgumentName) ?? false);
        return request;
    }

    private static EntityDeleteRequest BuildDeleteRequest(McpEntityRegistration registration, EntityRequestContext context, JsonObject args)
    {
        var idNode = TryGet(args, "id") ?? throw new JsonException("Missing required 'id' parameter.");
        return new EntityDeleteRequest
        {
            Context = context,
            Id = ConvertValue(idNode, registration.KeyType),
            Set = Partition(args),
            Accept = ReadString(args, "accept"),
            DryRun = ReadBool(args, McpDryRun.ArgumentName) ?? false
        };
    }

    private static EntityDeleteManyRequest BuildDeleteManyRequest(McpEntityRegistration registration, EntityRequestContext context, JsonObject args)
    {
        var idsNode = TryGet(args, "ids") ?? throw new JsonException("Missing required 'ids' collection.");
        return new EntityDeleteManyRequest
        {
            Context = context,
            Ids = ConvertKeyCollection(idsNode, registration.KeyType),
            Set = Partition(args),
            DryRun = ReadBool(args, McpDryRun.ArgumentName) ?? false
        };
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

    private static object BuildPatchRequest(
        McpEntityRegistration registration,
        McpToolDefinition tool,
        EntityRequestContext context,
        JsonObject args,
        FieldAccess fields)
    {
        var requestType = typeof(EntityPatchRequest<>).MakeGenericType(registration.EntityType);
        var request = Activator.CreateInstance(requestType)!;
        SetProperty(request, nameof(EntityPatchRequest<object>.Context), context);
        var idNode = TryGet(args, "id") ?? throw new JsonException("Missing required 'id' parameter.");
        var id = ConvertValue(idNode, registration.KeyType);
        SetProperty(request, nameof(EntityPatchRequest<object>.Id), id);
        var patchNode = TryGet(args, "patch") ?? throw new JsonException("Missing required 'patch' payload.");
        if (patchNode is not JsonArray patchArray) throw new JsonException("Expected a JSON Patch operations array.");
        var ops = patchArray.Deserialize<PatchOp[]>(KoanJson.WireOptions)
            ?? throw new JsonException("Unable to read JSON Patch operations.");
        if (ops.Any(op => op is null || string.IsNullOrWhiteSpace(op.Op) || op.Path is null))
            throw new JsonException("Unable to read JSON Patch operations.");

        IReadOnlyCollection<string>? writes = null;
        if (tool.ControllerOperation?.Writes is not null)
        {
            var targets = ops
                .SelectMany(change => new[] { change.Path, string.Equals(change.Op, "move", StringComparison.OrdinalIgnoreCase) ? change.From : null })
                .Where(path => !string.IsNullOrEmpty(path))
                .Select(path => path!.TrimStart('/').Split('/')[0]);
            writes = ValidateWrittenMembers(tool.ControllerOperation, targets, checkRequired: false, body: null);
        }

        fields.DemandPatch(ops);
        var set = Partition(args);
        SetProperty(request, nameof(EntityPatchRequest<object>.Patch), BuildPatchPayload(registration.EntityType, id, set, ops));
        SetProperty(request, nameof(EntityPatchRequest<object>.Set), set);
        SetProperty(request, nameof(EntityPatchRequest<object>.Accept), ReadString(args, "accept"));
        SetProperty(request, nameof(EntityPatchRequest<object>.DryRun), ReadBool(args, McpDryRun.ArgumentName) ?? false);
        SetProperty(request, nameof(EntityPatchRequest<object>.Writes), writes);
        return request;
    }

    private static object BuildTransitionRequest(
        McpEntityRegistration registration,
        McpToolDefinition tool,
        EntityRequestContext context,
        JsonObject args)
    {
        var verb = tool.TransitionVerb
            ?? throw new InvalidOperationException($"Tool '{tool.Name}' is missing TransitionVerb.");

        var idNode = TryGet(args, "id") ?? throw new JsonException("Missing required 'id' parameter.");
        var id = ConvertValue(idNode, registration.KeyType);

        object? expectedVersion = null;
        if (TryGet(args, "expectedVersion") is { } versionNode && versionNode.GetValueKind() != JsonValueKind.Null)
        {
            var versionType = Koan.Data.Core.Model.EntityShape.TryFor(registration.EntityType, out var shape)
                && shape.VersionToken is { } vt
                ? vt.PropertyType
                : typeof(string);
            expectedVersion = ConvertValue(versionNode, versionType);
        }

        JsonObject? body = null;
        foreach (var kv in args)
        {
            if (IsReservedTransitionArgument(kv.Key)) continue;
            body ??= new JsonObject();
            body[kv.Key] = kv.Value?.DeepClone();
        }

        var requestType = typeof(EntityTransitionRequest<>).MakeGenericType(registration.EntityType);
        var request = Activator.CreateInstance(requestType)!;
        SetProperty(request, nameof(EntityTransitionRequest<object>.Context), context);
        SetProperty(request, nameof(EntityTransitionRequest<object>.Id), id);
        SetProperty(request, nameof(EntityTransitionRequest<object>.Verb), verb);
        SetProperty(request, nameof(EntityTransitionRequest<object>.Body), body);
        SetProperty(request, nameof(EntityTransitionRequest<object>.Set), Partition(args));
        SetProperty(request, nameof(EntityTransitionRequest<object>.Accept), ReadString(args, "accept"));
        SetProperty(request, nameof(EntityTransitionRequest<object>.DryRun),
            ReadBool(args, McpDryRun.ArgumentName) ?? ReadBool(args, "dryRun") ?? false);
        SetProperty(request, nameof(EntityTransitionRequest<object>.ExpectedVersion), expectedVersion);
        return request;
    }

    private static bool IsReservedTransitionArgument(string key)
        => string.Equals(key, "id", StringComparison.OrdinalIgnoreCase)
           || string.Equals(key, KoanWebConstants.Query.Set, StringComparison.OrdinalIgnoreCase)
           || string.Equals(key, "expectedVersion", StringComparison.OrdinalIgnoreCase)
           || string.Equals(key, McpDryRun.ArgumentName, StringComparison.OrdinalIgnoreCase)
           || string.Equals(key, "dryRun", StringComparison.OrdinalIgnoreCase)
           || string.Equals(key, "accept", StringComparison.OrdinalIgnoreCase)
           || string.Equals(key, McpCorrelation.ArgumentName, StringComparison.OrdinalIgnoreCase);

    private static IReadOnlyCollection<string> ValidateWrittenMembers(
        EntityOperation operation,
        IEnumerable<string> wireNames,
        bool checkRequired,
        JsonObject? body)
    {
        var allowed = operation.Writes!;
        var writes = new List<string>();
        foreach (var name in wireNames)
        {
            var match = allowed.FirstOrDefault(member =>
                string.Equals(EntityOperation.WireName(member), name, StringComparison.OrdinalIgnoreCase)
                || string.Equals(member.Name, name, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                writes.Add(match.Name);
            }
            else if (!operation.InputMembers.Any(input =>
                string.Equals(EntityOperation.WireName(input), name, StringComparison.OrdinalIgnoreCase)
                || string.Equals(input.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                throw new McpRefusalException(Reason.Invalid(name, $"This address does not write '{name}'."));
            }
        }

        if (checkRequired && body is not null)
        {
            foreach (var requiredName in operation.WritesRequired)
            {
                var member = allowed.FirstOrDefault(m => m.Name == requiredName);
                if (member is null) continue;
                var wireName = EntityOperation.WireName(member);
                var found = (McpJson.TryGet(body, wireName) ?? McpJson.TryGet(body, member.Name));
                if (found is null || found.GetValueKind() == JsonValueKind.Null)
                {
                    throw new McpRefusalException(Reason.Invalid(wireName, $"'{wireName}' is required."));
                }
            }
        }

        return writes;
    }

    private static object BuildPatchPayload(Type entityType, object id, string? set, IReadOnlyList<PatchOp> ops)
    {
        // ARCH-0150: PatchPayload<TKey> closes through the Entity's generated operations, so a value-type key
        // (Entity<Guid>, Entity<long>) keeps native code under NativeAOT; no MakeGenericType over the key.
        var shape = Koan.Data.Core.Model.EntityShape.For(entityType);
        return shape.Accept(new PatchPayloadFactory(shape, id, set, ops));
    }

    private sealed class PatchPayloadFactory(Koan.Data.Core.Model.EntityShape shape, object id, string? set, IReadOnlyList<PatchOp> ops)
        : Koan.Data.Core.Model.IEntityKeyVisitor<object>
    {
        public object Visit<TEntity, TKey>()
            where TEntity : class, Koan.Data.Abstractions.IEntity<TKey>
            where TKey : notnull
        {
            var key = id is TKey typed ? typed : (TKey)shape.ParseKeyBoxed(id);
            return new PatchPayload<TKey>(key, set, null, "json-patch", ops, null);
        }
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

    private static IReadOnlyCollection<object> ConvertKeyCollection(JsonNode node, Type keyType)
    {
        if (node is not JsonArray array)
        {
            throw new JsonException("Expected an array of identifiers.");
        }

        var list = new List<object>(array.Count);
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
