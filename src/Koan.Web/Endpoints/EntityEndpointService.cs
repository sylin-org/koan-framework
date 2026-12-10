using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Koan.Core.Capabilities;
using Koan.Core.Security;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Core;
using Koan.Data.Core.Commands;
using Koan.Data.Core.Lifecycle;
using Koan.Data.Core.Model;
using Koan.Data.Core.Querying;
using Koan.Data.Core.Relationships;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Instructions;
using Koan.Web.Attributes;
using Koan.Web.Authorization;
using Koan.Web.Controllers;
using Koan.Web.Hooks;
using Koan.Web.Infrastructure;

namespace Koan.Web.Endpoints;

internal sealed class EntityEndpointService<TEntity> : IEntityEndpointService<TEntity>
    where TEntity : class, IEntity
{
    internal const string IfMatchSuppliedKey = "Koan.Web.IfMatchSupplied";

    private readonly IEntityEndpointService<TEntity> _inner;

    public EntityEndpointService(
        IDataService dataService,
        IEntityHookPipeline<TEntity> hookPipeline,
        IAuthorize? authorize = null,
        IAccessGateCache? gateCache = null,
        ILogger<EntityEndpointService<TEntity>>? logger = null,
        IHiddenRowProbe? hiddenRows = null)
    {
        ArgumentNullException.ThrowIfNull(dataService);
        ArgumentNullException.ThrowIfNull(hookPipeline);
        // ARCH-0150: the key-typed service closes inside the Entity's own generated operations (EntityOperations.Accept), so a
        // value-type key (Entity<Guid>, Entity<long>) has native code under NativeAOT; no MakeGenericType over the key.
        _inner = EntityOperations.For(typeof(TEntity)).Accept(
            new TypedServiceFactory(dataService, hookPipeline, authorize, gateCache, logger, hiddenRows));
    }

    /// <summary>Builds <see cref="TypedEntityEndpointService{TEntity, TKey}"/> with the Entity's key type as a static type argument.</summary>
    private sealed class TypedServiceFactory(
        IDataService dataService,
        IEntityHookPipeline<TEntity> hookPipeline,
        IAuthorize? authorize,
        IAccessGateCache? gateCache,
        ILogger? logger,
        IHiddenRowProbe? hiddenRows) : IEntityKeyVisitor<IEntityEndpointService<TEntity>>
    {
        public IEntityEndpointService<TEntity> Visit<TShaped, TKey>()
            where TShaped : class, IEntity<TKey>
            where TKey : notnull
            // TShaped is TEntity: the shape visits its own Entity type, so both casts are identity conversions.
            => (IEntityEndpointService<TEntity>)(object)new TypedEntityEndpointService<TShaped, TKey>(
                dataService,
                (IEntityHookPipeline<TShaped>)(object)hookPipeline,
                authorize,
                gateCache,
                logger,
                hiddenRows);
    }

    public async Task<EntityCollectionResult<TEntity>> GetCollection(EntityCollectionRequest request)
    {
        using var _ = EntityRequestContext.Enter(request.Context);
        return await _inner.GetCollection(request).ConfigureAwait(false);
    }

    public async Task<EntityCollectionResult<TEntity>> Query(EntityQueryRequest request)
    {
        using var _ = EntityRequestContext.Enter(request.Context);
        return await _inner.Query(request).ConfigureAwait(false);
    }

    public async Task<EntityModelResult<TEntity>> GetNew(EntityGetNewRequest request)
    {
        using var _ = EntityRequestContext.Enter(request.Context);
        return await _inner.GetNew(request).ConfigureAwait(false);
    }

    public async Task<EntityModelResult<TEntity>> GetById(EntityGetByIdRequest request)
    {
        using var _ = EntityRequestContext.Enter(request.Context);
        return await _inner.GetById(request).ConfigureAwait(false);
    }

    public async Task<EntityModelResult<TEntity>> Upsert(EntityUpsertRequest<TEntity> request)
    {
        using var _ = EntityRequestContext.Enter(request.Context);
        return await _inner.Upsert(request).ConfigureAwait(false);
    }

    public async Task<EntityEndpointResult> UpsertMany(EntityUpsertManyRequest<TEntity> request)
    {
        using var _ = EntityRequestContext.Enter(request.Context);
        return await _inner.UpsertMany(request).ConfigureAwait(false);
    }

    public async Task<EntityModelResult<TEntity>> Delete(EntityDeleteRequest request)
    {
        using var _ = EntityRequestContext.Enter(request.Context);
        return await _inner.Delete(request).ConfigureAwait(false);
    }

    public async Task<EntityEndpointResult> DeleteMany(EntityDeleteManyRequest request)
    {
        using var _ = EntityRequestContext.Enter(request.Context);
        return await _inner.DeleteMany(request).ConfigureAwait(false);
    }

    public async Task<EntityEndpointResult> DeleteByQuery(EntityDeleteByQueryRequest request)
    {
        using var _ = EntityRequestContext.Enter(request.Context);
        return await _inner.DeleteByQuery(request).ConfigureAwait(false);
    }

    public async Task<EntityEndpointResult> DeleteAll(EntityDeleteAllRequest request)
    {
        using var _ = EntityRequestContext.Enter(request.Context);
        return await _inner.DeleteAll(request).ConfigureAwait(false);
    }

    public async Task<EntityModelResult<TEntity>> Patch(EntityPatchRequest<TEntity> request)
    {
        using var _ = EntityRequestContext.Enter(request.Context);
        return await _inner.Patch(request).ConfigureAwait(false);
    }

    public async Task<EntityModelResult<TEntity>> Transition(EntityTransitionRequest<TEntity> request)
    {
        using var _ = EntityRequestContext.Enter(request.Context);
        return await _inner.Transition(request).ConfigureAwait(false);
    }
}

internal sealed class TypedEntityEndpointService<TEntity, TKey> : IEntityEndpointService<TEntity>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    private const string IfMatchSuppliedKey = EntityEndpointService<TEntity>.IfMatchSuppliedKey;
        private readonly IDataService _dataService;
        private readonly IEntityHookPipeline<TEntity> _hookPipeline;
        private readonly IAuthorize? _authorize;
        private readonly IAccessGateCache? _gateCache;
        private readonly ILogger? _logger;
        private readonly IHiddenRowProbe? _hiddenRows;

        // SEC-0005: an [Audit] entity writes one AgentAction per successful MUTATION (write/remove) through the normal
        // entity path; reads are never audited. Computed once per closed generic. A bulk op records one row (EntityId="").
        private static readonly bool IsAudited = typeof(TEntity).GetCustomAttribute<AuditAttribute>(inherit: true) is not null;

        public TypedEntityEndpointService(
            IDataService dataService,
            IEntityHookPipeline<TEntity> hookPipeline,
            IAuthorize? authorize = null,
            IAccessGateCache? gateCache = null,
            ILogger? logger = null,
            IHiddenRowProbe? hiddenRows = null)
        {
            _dataService = dataService ?? throw new ArgumentNullException(nameof(dataService));
            _hookPipeline = hookPipeline ?? throw new ArgumentNullException(nameof(hookPipeline));
            _authorize = authorize;
            _gateCache = gateCache;
            _logger = logger;
            _hiddenRows = hiddenRows;
        }

        private static TKey CoerceKey(object id)
            => id is TKey typed ? typed : (TKey)EntityDescriptor.For<TEntity>().CoerceKey(id);

        private static TKey GetTypedId(TEntity entity)
            => (TKey)EntityDescriptor.For<TEntity>().GetId(entity)!;

        private static async Task AuditMutation(EntityRequestContext context, string action, string entityId)
        {
            if (!IsAudited) return;
            await new AgentAction
            {
                Subject = AuthSubject.Id(context.User) ?? "anonymous",
                Resource = typeof(TEntity).Name,
                Action = action,
                EntityId = entityId,
                At = DateTimeOffset.UtcNow,
            }.Save(context.CancellationToken).ConfigureAwait(false);
        }

        // SEC-0043: the endpoint is the entity gate's first consumer. Its decision and row bounds are the admission's; the
        // gate keeps the decision on the request, so asking again for an action does not run the ladder twice.
        private Task<Admission<TEntity>> Judge(EntityRequestContext context, string action)
            => EntityGate.Admit<TEntity>(context, _authorize, action);

        private async Task<AuthorizeDecision?> Gate(EntityRequestContext context, string action)
            => (await Judge(context, action).ConfigureAwait(false)).Decision;

        private async Task AnnotateAccess(EntityRequestContext context)
        {
            if (_authorize is null) return;
            var verbs = new List<string>(3);
            if (await Gate(context, EntityAuthorizeActions.Read).ConfigureAwait(false) is null) verbs.Add(EntityAuthorizeActions.Read);
            if (!EntityStoragePolicies.For(typeof(TEntity)).ReadOnly)
            {
                if (await Gate(context, EntityAuthorizeActions.Write).ConfigureAwait(false) is null) verbs.Add(EntityAuthorizeActions.Write);
                if (await Gate(context, EntityAuthorizeActions.Remove).ConfigureAwait(false) is null) verbs.Add(EntityAuthorizeActions.Remove);
            }
            context.Headers["Koan-Access"] = string.Join(", ", verbs);
        }

        private static EntityCollectionResult<TEntity> CollectionDenied(EntityRequestContext context, AuthorizeDecision decision)
            => new(context, Array.Empty<TEntity>(), 0, payload: null, shortCircuit: decision);

        private static EntityModelResult<TEntity> ModelDenied(EntityRequestContext context, AuthorizeDecision decision)
            => new(context, default, payload: null, shortCircuit: decision);

        private static EntityEndpointResult Denied(EntityRequestContext context, AuthorizeDecision decision)
            => new(context, payload: null, shortCircuit: decision);

        private static async Task<IActionResult?> AdmitFields(EntityRequestContext context, Action<FieldAccess> inspect)
        {
            try
            {
                var fields = context.FieldAccess;
                if (fields is null)
                {
                    fields = await FieldAccess.Prepare(typeof(TEntity), context.Services, context.User,
                        context.CancellationToken).ConfigureAwait(false);
                    context.BindFieldAccess(fields);
                }
                if (!fields.IsCurrent(typeof(TEntity), context.User))
                    throw new InvalidOperationException("Field access no longer matches the entity or request principal.");
                inspect(fields);
                return null;
            }
            catch (Exception error) when (error is UnauthorizedAccessException or NotSupportedException
                or InvalidOperationException or FilterParseException or InvalidFilterFieldException)
            {
                context.Headers.Clear();
                context.Items.Remove(AccessProjection.ManifestKey);
                return new Problem(
                    error is UnauthorizedAccessException ? StatusCodes.Status403Forbidden : StatusCodes.Status400BadRequest,
                    error.Message,
                    error is UnauthorizedAccessException ? KoanWebConstants.Codes.FieldAccess.Denied
                        : KoanWebConstants.Codes.FieldAccess.Unsupported).ToResult();
            }
        }

        private static void Admit(FieldAccess fields, IReadOnlyCollection<string>? writes)
        {
            if (writes is null)
            {
                fields.DemandReplacement();
                return;
            }
            foreach (var member in writes) fields.DemandWritePath(member);
        }

        // SEC-0044: a wire-bound candidate keeps every server-owned member the stored row holds (null stored: a create).
        private static Task<IActionResult?> AdmitServerOwned(EntityRequestContext context, TEntity candidate, TEntity? stored)
            => AdmitFields(context, fields =>
            {
                if (fields.HasServerOwned) fields.DemandServerOwned(candidate, stored);
            });

        // A body's __koan_type picks the variant the wire row materializes as. The route's own type, or no discriminator, is
        // the route's gate (already decided); any other type is a write of that variant, so the caller must be admitted to write it.
        private async Task<AuthorizeDecision?> VariantRefusal(EntityRequestContext context, IEnumerable<TEntity> models)
        {
            Type? checkedType = null;
            foreach (var model in models)
            {
                var named = model.GetType();
                if (named == typeof(TEntity) || named == checkedType) continue;
                if (await EntityAuthorization.Decide(_authorize, context.User, EntityAuthorizeActions.Write, named,
                        context.CancellationToken).ConfigureAwait(false) is { } refused)
                    return refused;
                checkedType = named;
            }
            return null;
        }

        // Restoring a soft-deleted row is a removal-grade act: a wire write that would make a hidden row live again needs the
        // Remove permission on that row, not only Write. Null when the write restores nothing; otherwise the refusal.
        private async Task<(AuthorizeDecision? Denied, bool Absent)> RestoreRefusal(EntityRequestContext context, TKey id)
        {
            if (_hiddenRows is null || !EntityDescriptor.For<TEntity>().IsSoftDelete) return (null, false);
            if (await _hiddenRows.Find<TEntity, TKey>(id, context.CancellationToken).ConfigureAwait(false) is not { } hidden)
                return (null, false);
            var removal = await Judge(context, EntityAuthorizeActions.Remove).ConfigureAwait(false);
            if (removal.Decision is { } denied) return (denied, false);
            var admitted = removal.Admitted!;
            return await admitted.Within(hidden, admitted.RemoveBound, context.CancellationToken).ConfigureAwait(false)
                ? (null, false)
                : (null, true);
        }

        private static async Task<bool> HasServerOwned(EntityRequestContext context)
        {
            var owned = false;
            await AdmitFields(context, fields => owned = fields.HasServerOwned).ConfigureAwait(false);
            return owned;
        }

        private static Task<IActionResult?> AdmitFieldOutput(EntityRequestContext context, object? payload)
            => AdmitFields(context, fields =>
            {
                if (!fields.HasRestrictions) return;
                var value = payload switch
                {
                    ObjectResult result => result.Value,
                    JsonResult result => result.Value,
                    _ => payload
                };
                if (value is string or System.Text.Json.Nodes.JsonNode or System.Text.Json.JsonElement or System.Text.Json.JsonDocument or byte[]
                    || value is IActionResult and not StatusCodeResult)
                    throw new NotSupportedException("Conditional entity fields require a typed output. Return the entity or a typed view instead of a raw or pre-serialized replacement.");
            });

        private static void AdmitCallerQuery(FieldAccess fields, string? filterJson, QueryOptions options)
        {
            if (!string.IsNullOrWhiteSpace(filterJson)) fields.DemandFilter(JsonFilterParser.Parse<TEntity>(filterJson));
            foreach (var sort in options.Sort) fields.DemandReadPath(sort.Path.DotPath);
            fields.DemandShape(options.Shape);
        }

        private bool RaisesDeleteHooks(EntityRequestContext context)
            => _hookPipeline is not DefaultEntityHookPipeline<TEntity> pipeline || pipeline.HasModelHooks || context.Owner is IModelHook<TEntity>;

        private async Task<bool> BeforeDeleteAll(HookContext<TEntity> hookContext, IEnumerable<TEntity> rows)
        {
            foreach (var row in rows)
                if (!await _hookPipeline.BeforeDelete(hookContext, row)) return false;
            return true;
        }

        private async Task<bool> AfterDeleteAll(HookContext<TEntity> hookContext, IEnumerable<TEntity> rows)
        {
            foreach (var row in rows)
                if (!await _hookPipeline.AfterDelete(hookContext, row)) return false;
            return true;
        }

        private static async Task<List<TEntity>> RowsInBound(IReadOnlyCollection<TKey> ids, Filter? bound, CancellationToken ct)
        {
            // One read, whatever the bound holds: the read executor places the bound (the store applies what it can, Koan the rest).
            var keys = ids.Distinct().Select(static id => (object?)id).ToArray();
            var found = (await Data<TEntity, TKey>.All(QueryDefinition.All.Where(
                Filter.And(Filter.In(nameof(IEntity<TKey>.Id), keys), bound)), ct)).ToDictionary(GetTypedId);
            var rows = new List<TEntity>(ids.Count);
            foreach (var id in ids)
                if (found.TryGetValue(id, out var row)) rows.Add(row);
            return rows;
        }

        private static IConditionalDeleteRepository<TEntity, TKey>? GuardedDeletes(Filter? bound)
        {
            if (bound is null || Filter.HasCounterpart(bound) || EntityContext.Current?.TransactionCoordinator is not null)
                return null;
            if (Data<TEntity, TKey>.As<IConditionalDeleteRepository<TEntity, TKey>>() is not { } conditional) return null;
            var support = DataCapabilities.For(conditional, conditional.GetType().Name).FilterSupport;
            return FilterSplitter.Split(bound, support, typeof(TEntity)).Residual is null ? conditional : null;
        }

        private static async Task<bool> DeleteWithin(TKey id, Filter? bound, CancellationToken ct)
        {
            if (GuardedDeletes(bound) is { } guarded)
            {
                try { return await guarded.ConditionalDelete(id, bound!, ct); }
                catch (NotSupportedException) { }
            }
            return await Data<TEntity, TKey>.Delete(id, ct);
        }

        private static async Task<int> DeleteManyWithin(IReadOnlyCollection<TKey> ids, Filter? bound, CancellationToken ct)
        {
            if (GuardedDeletes(bound) is { } guarded)
            {
                try { return await guarded.ConditionalDeleteMany(ids as IReadOnlyList<TKey> ?? ids.ToList(), bound!, ct); }
                catch (NotSupportedException) { }
            }
            return await Data<TEntity, TKey>.DeleteMany(ids, ct);
        }

        private static (AccessFilter<TEntity>? Create, AccessFilter<TEntity>? Update) MutationConstraints(Admitted<TEntity> admitted)
        {
            if (admitted.Accessor is null) return (null, null);
            var create = admitted.Constraint(AccessAction.Create)!;
            var update = admitted.Constraint(AccessAction.Update)!;
            return create.HasStamps || create.Filter is not null || update.HasStamps || update.Filter is not null
                ? (create, update)
                : (null, null);
        }

        // SEC-0043 §3: a write reaches only a row the caller's read constraint lets it see, as a removal already does.
        private static Task<bool> WithinReadFloor(Admitted<TEntity> admitted, TEntity row, CancellationToken ct)
            => admitted.Within(row, admitted.ReadFloor, ct);

        private async Task<bool> CoarseAllows(EntityRequestContext context, string action)
            => _authorize is null || await Gate(context, action).ConfigureAwait(false) is null;

        private async Task<RowProjection<TEntity>> CreateProjector(EntityRequestContext context,
            Filter? frozenReadFilter, EndpointReadProof<TEntity, TKey>? proof = null)
        {
            var readOnly = EntityStoragePolicies.For(typeof(TEntity)).ReadOnly;
            var coarseRead = await CoarseAllows(context, EntityAuthorizeActions.Read).ConfigureAwait(false);
            var coarseWrite = !readOnly && await CoarseAllows(context, EntityAuthorizeActions.Write).ConfigureAwait(false);
            var coarseRemove = !readOnly && await CoarseAllows(context, EntityAuthorizeActions.Remove).ConfigureAwait(false);

            var gate = _gateCache?.GetOrCompile(typeof(TEntity)) ?? AccessGateCache.Compile(typeof(TEntity));
            // The row bounds are the read admission's; the coarse verbs above were each decided by the gate.
            var admitted = (await Judge(context, EntityAuthorizeActions.Read).ConfigureAwait(false)).Admitted;
            var accessor = admitted?.Accessor;
            var authed = context.User.Identity?.IsAuthenticated == true;
            var owner = accessor?.OwnerExpression?.Compile();

            var writeFilter = accessor is null ? null : admitted!.Constraint(AccessAction.Update)!.Filter;
            var removeFilter = accessor is null ? null : admitted!.Constraint(AccessAction.Delete)!.Filter;
            var removeFollowsRead = accessor is not null && removeFilter is null;

            return new RowProjection<TEntity>(gate, context.User, coarseRead, coarseWrite, coarseRemove,
                owner, authed, frozenReadFilter, writeFilter, removeFilter, proof is null ? null : proof.Contains, removeFollowsRead);
        }

        private async Task<Dictionary<string, object>> BuildAccessManifest(EntityRequestContext context,
            IReadOnlyList<TEntity> rows, Filter? frozenReadFilter, EndpointReadProof<TEntity, TKey>? proof)
        {
            var projector = await CreateProjector(context, frozenReadFilter, proof).ConfigureAwait(false);
            var manifest = new Dictionary<string, object>(rows.Count, StringComparer.Ordinal);
            foreach (var row in rows)
            {
                var id = GetEntityId(row)?.ToString();
                if (id is null) continue;
                manifest[id] = new { can = projector.Can(row) };
            }
            context.Items[AccessProjection.ManifestKey] = manifest;
            return manifest;
        }

        private static bool ShouldProject(EntityRequestContext context, bool includeAccess, out bool wrapRest)
        {
            wrapRest = includeAccess;
            return includeAccess || context.Items.ContainsKey(AccessProjection.RequestKey);
        }

        public async Task<EntityCollectionResult<TEntity>> GetCollection(EntityCollectionRequest request)
        {
            var context = request.Context;
            context.Operation = EntityEndpointOperationKind.Collection;
            context.Options.Shape = request.Shape ?? context.Options.Shape;
            ApplyRelationshipRequest(context.Options, request.With);
            if (await Gate(context, EntityAuthorizeActions.Read).ConfigureAwait(false) is { } denied) return CollectionDenied(context, denied);
            if (await AdmitFields(context, fields => AdmitCallerQuery(fields, request.FilterJson, context.Options)) is { } fieldDenied)
                return new EntityCollectionResult<TEntity>(context, [], 0, null, fieldDenied);
            await AnnotateAccess(context).ConfigureAwait(false);
            var repo = _dataService.GetRepository<TEntity, TKey>();
            context.Capabilities = Capabilities(repo);

            var hookContext = _hookPipeline.CreateContext(context);

            if (!await _hookPipeline.BuildOptions(hookContext, context.Options))
            {
                return await CollectionShortCircuit(context, hookContext);
            }

            if (request.ApplyPagination)
                (context.Options.Page, context.Options.PageSize) = request.Policy.Clamp(context.Options.Page, context.Options.PageSize);
            var safetyLimit = request.AbsoluteMaxRecords > 0 ? request.AbsoluteMaxRecords : request.Policy.AbsoluteMaxRecords;

            QueryDefinition query;
            try
            {
                query = FreezeReadQuery(BuildQueryDefinition(request, context.Options),
                    request.FilterJson, request.IgnoreCase, context.Options);
            }
            catch (Exception ex) when (ex is InvalidOperationException or FilterParseException or InvalidFilterFieldException or NotSupportedException)
            {
                return new EntityCollectionResult<TEntity>(context, [], 0, null, Answers.Refused(context.User, Reason.Invalid(ex.Message)));
            }
            var frozenReadFilter = context.Options.Filter;
            var shape = context.Options.Shape;
            var wantsRelationships = context.Options.WantsRelationships;
            var proof = EndpointReadProof<TEntity, TKey>.Prepare(context, query);

            if (!await _hookPipeline.BeforeCollection(hookContext, context.Options))
            {
                return await CollectionShortCircuit(context, hookContext, proof is not null);
            }
            if (proof is not null && !proof.IsRequestUnchanged(context))
                return new EntityCollectionResult<TEntity>(context, [], 0, null, ReadEvidenceChanged(context));

            RepositoryQueryResult queryResult;
            long total;
            try
            {
                queryResult = request.Keyset is { } keyset
                    ? await ContinueCollection(query, keyset, context)
                    : await QueryCollection(query, context.Options.Q, request.AllowRawQuery, safetyLimit, context.CancellationToken);
                total = queryResult.Total;
            }
            catch (FreeTextRefusedException refused)
            {
                return new EntityCollectionResult<TEntity>(context, [], 0, null, FreeTextRefused(refused));
            }
            catch (Exception ex) when (ex is InvalidOperationException or FilterParseException or InvalidFilterFieldException or NotSupportedException)
            {
                return new EntityCollectionResult<TEntity>(context, [], 0, null, Answers.Refused(context.User, Reason.Invalid(ex.Message)));
            }

            if (queryResult.ExceededSafetyLimit)
            {
                _logger?.LogWarning(
                    "EntityEndpointService<{Entity}> blocked unpaged response exceeding safety cap {Cap}. Path: {Path}. ReportedTotal: {Total}.",
                    typeof(TEntity).Name,
                    safetyLimit,
                    request.BasePath ?? context.HttpContext?.Request.Path.ToString() ?? "unknown",
                    queryResult.Total);

                return new EntityCollectionResult<TEntity>(context, [], queryResult.Total, null, TooLarge(safetyLimit));
            }

            var list = queryResult.Items.ToList();
            if (proof is not null && !proof.Bind(queryResult.ReadEvidence, list))
                return new EntityCollectionResult<TEntity>(context, [], 0, null, ReadEvidenceChanged(context));

            var shouldPaginate = request.ApplyPagination;

            if (shouldPaginate)
            {
                context.Headers["X-Page"] = context.Options.Page.ToString();
                context.Headers["X-Page-Size"] = context.Options.PageSize.ToString();
                if (request.IncludeTotalCount)
                {
                    var totalPages = context.Options.PageSize > 0 ? (int)Math.Ceiling((double)total / context.Options.PageSize) : 0;
                    context.Headers["X-Total-Pages"] = totalPages.ToString();
                    context.Headers["X-Total-Count"] = total.ToString();

                    if (!string.IsNullOrWhiteSpace(request.BasePath) && request.QueryParameters.Count > 0 && totalPages > 0)
                    {
                        var links = BuildLinkHeaders(request.BasePath!, request.QueryParameters, context.Options.Page, context.Options.PageSize, totalPages);
                        if (links.Length > 0)
                        {
                            context.Headers["Link"] = string.Join(", ", links);
                        }
                    }
                }
            }
            else if (request.IncludeTotalCount)
            {
                context.Headers["X-Total-Count"] = total.ToString();
            }

            if (!await _hookPipeline.AfterCollection(hookContext, list))
            {
                return await CollectionShortCircuit(context, hookContext, proof is not null);
            }
            if (proof is not null && !proof.IsValid(context, list))
                return new EntityCollectionResult<TEntity>(context, [], 0, null, ReadEvidenceChanged(context));

            object payload = list;
            var relationshipEvidence = new List<Func<bool>>();
            var projectionSourcesUnchanged = CaptureProjectionSources(context, query, list, proof);
            var emit = await _hookPipeline.EmitCollection(hookContext, list);
            if (hookContext.IsShortCircuited) return await CollectionShortCircuit(context, hookContext, proof is not null);
            if (emit.payload is EmitDecision.DeferredProjection projection)
            {
                if (!ProjectionKeySupported())
                    return new EntityCollectionResult<TEntity>(context, [], 0, null, ProjectionKeyRejected());
                if (!IsFlatProjection(context.Options))
                    return new EntityCollectionResult<TEntity>(context, [], 0, null, ProjectionShapeRejected());
                if (!projection.Matches(list) || !projectionSourcesUnchanged())
                    return new EntityCollectionResult<TEntity>(context, [], 0, null, ReadEvidenceChanged(context));
                try
                {
                    var projected = projection.Map(projectionSourcesUnchanged);
                    if (projected is null)
                        return new EntityCollectionResult<TEntity>(context, [], 0, null, ReadEvidenceChanged(context));
                    payload = projected;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return new EntityCollectionResult<TEntity>(context, [], 0, null, ProjectionFailed(context, ex));
                }
            }
            else if (emit.replaced)
            {
                if (proof is not null)
                    return new EntityCollectionResult<TEntity>(context, [], 0, null, ReadEvidenceChanged(context));
                payload = emit.payload;
            }
            if (proof is not null && !proof.IsValid(context, list))
                return new EntityCollectionResult<TEntity>(context, [], 0, null, ReadEvidenceChanged(context));

            var continued = request.Keyset is not null && (!emit.replaced || emit.payload is EmitDecision.DeferredProjection);

            if (!emit.replaced && wantsRelationships)
            {
                try
                {
                    payload = await EnrichRelationships(list, context, request.Set, relationshipEvidence);
                }
                catch (RelationshipQueryRejectedException ex)
                {
                    return new EntityCollectionResult<TEntity>(context, list, total, null, RelationshipRejectedResult(ex));
                }
                catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException)
                {
                    return new EntityCollectionResult<TEntity>(context, [], 0, null, Answers.Refused(context.User, Reason.Invalid(ex.Message)));
                }
            }
            else if (!emit.replaced && !string.IsNullOrWhiteSpace(shape))
            {
                if (await AdmitFields(context, fields => fields.DemandShape(shape)) is { } shapeDenied)
                    return new EntityCollectionResult<TEntity>(context, [], 0, null, shapeDenied);
                payload = ApplyShape(shape, list);
            }

            if (continued) payload = new ContinuedList(payload, context.Next);

            if (await AdmitFieldOutput(context, WrappedPayload.Unwrap(payload)) is { } fieldOutputDenied)
                return new EntityCollectionResult<TEntity>(context, [], 0, null, fieldOutputDenied);

            ApplyViewHeader(context, request.Accept);

            CopyHookHeaders(context, hookContext);

            if (ShouldProject(context, request.IncludeAccess, out var wrapAccess))
            {
                var manifest = await BuildAccessManifest(context, list, frozenReadFilter, proof).ConfigureAwait(false);
                if (wrapAccess) payload = AccessProjection.Wrap(payload, manifest);
            }

            if ((proof is not null && !proof.IsValid(context, list))
                || (emit.payload is EmitDecision.DeferredProjection && !projectionSourcesUnchanged())
                || relationshipEvidence.Any(check => !check()))
                return new EntityCollectionResult<TEntity>(context, [], 0, null, ReadEvidenceChanged(context));
            return new EntityCollectionResult<TEntity>(context, list, total, payload);
        }

        public async Task<EntityCollectionResult<TEntity>> Query(EntityQueryRequest request)
        {
            var context = request.Context;
            context.Operation = EntityEndpointOperationKind.Query;
            if (await Gate(context, EntityAuthorizeActions.Read).ConfigureAwait(false) is { } denied) return CollectionDenied(context, denied);
            if (await AdmitFields(context, fields => AdmitCallerQuery(fields, request.FilterJson, context.Options)) is { } fieldDenied)
                return new EntityCollectionResult<TEntity>(context, [], 0, null, fieldDenied);
            await AnnotateAccess(context).ConfigureAwait(false);
            var repo = _dataService.GetRepository<TEntity, TKey>();
            context.Capabilities = Capabilities(repo);

            var hookContext = _hookPipeline.CreateContext(context);

            if (!await _hookPipeline.BuildOptions(hookContext, context.Options))
            {
                return await CollectionShortCircuit(context, hookContext);
            }

            var policy = request.Policy ?? PaginationPolicy.Resolve(context.Services, null);
            (context.Options.Page, context.Options.PageSize) = policy.Clamp(context.Options.Page, context.Options.PageSize);

            QueryDefinition query;
            try
            {
                var definition = QueryDefinition.All.ForPartition(request.Set).WithSort(context.Options.Sort.ToArray())
                    .WithCountStrategy(policy.IncludeCount ? CountStrategy.Optimized : null)
                    .WithPagination(context.Options.Page, context.Options.PageSize);
                query = FreezeReadQuery(definition, request.FilterJson, request.IgnoreCase, context.Options);
            }
            catch (Exception ex) when (ex is InvalidOperationException or FilterParseException or InvalidFilterFieldException or NotSupportedException)
            {
                return new EntityCollectionResult<TEntity>(context, [], 0, null, Answers.Refused(context.User, Reason.Invalid(ex.Message)));
            }
            var frozenReadFilter = context.Options.Filter;
            var proof = EndpointReadProof<TEntity, TKey>.Prepare(context, query);

            if (!await _hookPipeline.BeforeCollection(hookContext, context.Options))
            {
                return await CollectionShortCircuit(context, hookContext, proof is not null);
            }
            if (proof is not null && !proof.IsRequestUnchanged(context))
                return new EntityCollectionResult<TEntity>(context, [], 0, null, ReadEvidenceChanged(context));

            RepositoryQueryResult queryResult;
            long total;
            try
            {
                queryResult = await QueryCollection(query, context.Options.Q, request.AllowRawQuery,
                    policy.AbsoluteMaxRecords, context.CancellationToken);
                total = queryResult.Total;
            }
            catch (FreeTextRefusedException refused)
            {
                return new EntityCollectionResult<TEntity>(context, [], 0, null, FreeTextRefused(refused));
            }
            catch (Exception ex) when (ex is InvalidOperationException or FilterParseException or InvalidFilterFieldException or NotSupportedException)
            {
                return new EntityCollectionResult<TEntity>(context, [], 0, null, Answers.Refused(context.User, Reason.Invalid(ex.Message)));
            }

            if (queryResult.ExceededSafetyLimit)
                return new EntityCollectionResult<TEntity>(context, [], queryResult.Total, null, TooLarge(policy.AbsoluteMaxRecords));

            var list = queryResult.Items.ToList();
            if (proof is not null && !proof.Bind(queryResult.ReadEvidence, list))
                return new EntityCollectionResult<TEntity>(context, [], 0, null, ReadEvidenceChanged(context));
            if (context.Options.PageSize > 0)
            {
                context.Headers["X-Page"] = context.Options.Page.ToString();
                context.Headers["X-Page-Size"] = context.Options.PageSize.ToString();
                if (policy.IncludeCount) context.Headers["X-Total-Count"] = total.ToString();
            }

            if (!await _hookPipeline.AfterCollection(hookContext, list))
            {
                return await CollectionShortCircuit(context, hookContext, proof is not null);
            }
            if (proof is not null && !proof.IsValid(context, list))
                return new EntityCollectionResult<TEntity>(context, [], 0, null, ReadEvidenceChanged(context));

            ApplyViewHeader(context, request.Accept);

            var projectionSourcesUnchanged = CaptureProjectionSources(context, query, list, proof);
            var emit = await _hookPipeline.EmitCollection(hookContext, list);
            if (hookContext.IsShortCircuited) return await CollectionShortCircuit(context, hookContext, proof is not null);
            object payload = emit.replaced ? emit.payload : list;
            if (emit.payload is EmitDecision.DeferredProjection projection)
            {
                if (!ProjectionKeySupported())
                    return new EntityCollectionResult<TEntity>(context, [], 0, null, ProjectionKeyRejected());
                if (!IsFlatProjection(context.Options))
                    return new EntityCollectionResult<TEntity>(context, [], 0, null, ProjectionShapeRejected());
                if (!projection.Matches(list) || !projectionSourcesUnchanged())
                    return new EntityCollectionResult<TEntity>(context, [], 0, null, ReadEvidenceChanged(context));
                try
                {
                    var projected = projection.Map(projectionSourcesUnchanged);
                    if (projected is null)
                        return new EntityCollectionResult<TEntity>(context, [], 0, null, ReadEvidenceChanged(context));
                    payload = projected;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return new EntityCollectionResult<TEntity>(context, [], 0, null, ProjectionFailed(context, ex));
                }
            }
            else if (proof is not null && emit.replaced)
                return new EntityCollectionResult<TEntity>(context, [], 0, null, ReadEvidenceChanged(context));
            CopyHookHeaders(context, hookContext);

            if (ShouldProject(context, includeAccess: false, out _))
            {
                await BuildAccessManifest(context, list, frozenReadFilter, proof).ConfigureAwait(false);
            }

            if ((proof is not null && !proof.IsValid(context, list))
                || (emit.payload is EmitDecision.DeferredProjection && !projectionSourcesUnchanged()))
                return new EntityCollectionResult<TEntity>(context, [], 0, null, ReadEvidenceChanged(context));
            if (await AdmitFieldOutput(context, payload) is { } finalFieldOutputDenied)
                return new EntityCollectionResult<TEntity>(context, [], 0, null, finalFieldOutputDenied);
            return new EntityCollectionResult<TEntity>(context, list, total, payload);
        }

        public async Task<EntityModelResult<TEntity>> GetNew(EntityGetNewRequest request)
        {
            var context = request.Context;
            context.Operation = EntityEndpointOperationKind.GetNew;
            if (await Gate(context, EntityAuthorizeActions.Read).ConfigureAwait(false) is { } denied) return ModelDenied(context, denied);
            await AnnotateAccess(context).ConfigureAwait(false);
            var repo = _dataService.GetRepository<TEntity, TKey>();
            context.Capabilities = Capabilities(repo);

            var hookContext = _hookPipeline.CreateContext(context);
            if (!await _hookPipeline.BuildOptions(hookContext, context.Options))
                return await ModelShortCircuit(context, hookContext);
            if (Filter.HasCounterpart(context.Options.Filter))
                return new EntityModelResult<TEntity>(context, null, null, Answers.Refused(context.User, Reason.Invalid(
                    "A new-entity template has no persisted identity to authorize against a counterpart. Query an existing entity instead.")));

            var model = Activator.CreateInstance<TEntity>();
            if (!await _hookPipeline.AfterModelFetch(hookContext, model))
                return await ModelShortCircuit(context, hookContext);

            ApplyViewHeader(context, request.Accept);

            var emit = await _hookPipeline.EmitModel(hookContext, model!);
            if (hookContext.IsShortCircuited) return await ModelShortCircuit(context, hookContext);
            var payload = emit.replaced ? emit.payload : model;
            if (await AdmitFieldOutput(context, payload) is { } fieldOutputDenied)
                return new EntityModelResult<TEntity>(context, null, null, fieldOutputDenied);
            CopyHookHeaders(context, hookContext);

            return new EntityModelResult<TEntity>(context, model, payload);
        }

        public async Task<EntityModelResult<TEntity>> GetById(EntityGetByIdRequest request)
        {
            var context = request.Context;
            context.Operation = EntityEndpointOperationKind.GetById;
            ApplyRelationshipRequest(context.Options, request.With);
            var admission = await Judge(context, EntityAuthorizeActions.Read).ConfigureAwait(false);
            if (admission.Decision is { } denied) return ModelDenied(context, denied);
            var admitted = admission.Admitted!;
            await AnnotateAccess(context).ConfigureAwait(false);
            var repo = _dataService.GetRepository<TEntity, TKey>();
            context.Capabilities = Capabilities(repo);

            var key = CoerceKey(request.Id);
            var hookContext = _hookPipeline.CreateContext(context);

            if (!await _hookPipeline.BuildOptions(hookContext, context.Options))
            {
                return await ModelShortCircuit(context, hookContext);
            }

            context.Options.Filter = Filter.Snapshot(context.Options.Filter);
            var frozenReadFilter = context.Options.Filter;
            using var partition = EntityContext.With(partition: request.Set);
            var query = QueryDefinition.All.ForPartition(request.Set).WithPagination(1, 1)
                .Where(Filter.And(Filter.Eq(nameof(IEntity<TKey>.Id), key), frozenReadFilter));
            var proof = EndpointReadProof<TEntity, TKey>.Prepare(context, query);

            if (!await _hookPipeline.BeforeModelFetch(hookContext, key.ToString() ?? ""))
            {
                return await ModelShortCircuit(context, hookContext, proof is not null);
            }
            if (proof is not null && !proof.IsRequestUnchanged(context))
                return new EntityModelResult<TEntity>(context, null, null, ReadEvidenceChanged(context));

            TEntity? model;
            if (proof is null)
            {
                model = await Data<TEntity, TKey>.Get(key, context.CancellationToken);
            }
            else
            {
                try
                {
                    var result = await Data<TEntity, TKey>.QueryWithoutCount(proof.Query.WithCountStrategy(null), context.CancellationToken);
                    if (!proof.Bind(result.ReadEvidence, result.Items))
                        return new EntityModelResult<TEntity>(context, null, null, ReadEvidenceChanged(context));
                    model = result.Items.SingleOrDefault();
                }
                catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
                {
                    return new EntityModelResult<TEntity>(context, null, null, Answers.Refused(context.User, Reason.Invalid(ex.Message)));
                }
            }
            if (!await _hookPipeline.AfterModelFetch(hookContext, model))
                return await ModelShortCircuit(context, hookContext, proof is not null);
            if (proof is not null && !proof.IsValid(context, model is null ? [] : [model]))
                return new EntityModelResult<TEntity>(context, null, null, ReadEvidenceChanged(context));
            if (model is null || (proof is null && !PassesRequestPredicates(model, frozenReadFilter)))
            {
                CopyHookHeaders(context, hookContext);
                return new EntityModelResult<TEntity>(context, null, null, Answers.Refused(context.User, Reason.Absent(Answers.Nothing)));
            }

            if (_authorize is not null && admitted.Accessor is not null)
            {
                var projector = await CreateProjector(context, frozenReadFilter, proof).ConfigureAwait(false);
                context.Headers["Koan-Access"] = string.Join(", ", projector.Can(model));
            }

            if (context.Options.WantsRelationships && model is EntityBase)
            {
                RelationshipGraph<TEntity> enriched;
                try
                {
                    var targets = context.Options.IncludeRelationships ? null : context.Options.RelationshipTargets;
                    enriched = await GovernedRelationshipExpander.Expand<TEntity, TKey>(model, key, context, targets: targets);
                }
                catch (RelationshipQueryRejectedException ex)
                {
                    return new EntityModelResult<TEntity>(context, model, null, RelationshipRejectedResult(ex));
                }
                catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException)
                {
                    return new EntityModelResult<TEntity>(context, null, null, Answers.Refused(context.User, Reason.Invalid(ex.Message)));
                }
                ApplyViewHeader(context, request.Accept);
                CopyHookHeaders(context, hookContext);
                if (proof is not null && !proof.IsValid(context, [model]))
                    return new EntityModelResult<TEntity>(context, null, null, ReadEvidenceChanged(context));
                return new EntityModelResult<TEntity>(context, model, enriched);
            }

            ApplyViewHeader(context, request.Accept);
            var emit = await _hookPipeline.EmitModel(hookContext, model);
            if (hookContext.IsShortCircuited) return await ModelShortCircuit(context, hookContext, proof is not null);
            if (proof is not null && emit.replaced)
                return new EntityModelResult<TEntity>(context, null, null, ReadEvidenceChanged(context));
            var payload = emit.replaced ? emit.payload : model;
            if (await AdmitFieldOutput(context, payload) is { } fieldOutputDenied)
                return new EntityModelResult<TEntity>(context, null, null, fieldOutputDenied);
            CopyHookHeaders(context, hookContext);
            if (proof is not null && !proof.IsValid(context, [model]))
                return new EntityModelResult<TEntity>(context, null, null, ReadEvidenceChanged(context));
            return new EntityModelResult<TEntity>(context, model, payload);
        }

        public async Task<EntityModelResult<TEntity>> Upsert(EntityUpsertRequest<TEntity> request)
        {
            var context = request.Context;
            context.Operation = EntityEndpointOperationKind.Upsert;
            if (request.ExpectedVersion is not null) context.Items[IfMatchSuppliedKey] = true;
            var admission = await Judge(context, EntityAuthorizeActions.Write).ConfigureAwait(false);
            if (admission.Decision is { } denied) return ModelDenied(context, denied);
            var admitted = admission.Admitted!;
            if (await AdmitFields(context, fields => Admit(fields, request.Writes)) is { } fieldDenied)
                return new EntityModelResult<TEntity>(context, null, null, fieldDenied);
            if (await VariantRefusal(context, [request.Model]).ConfigureAwait(false) is { } variantDenied)
                return ModelDenied(context, variantDenied);
            await AnnotateAccess(context).ConfigureAwait(false);
            using var _ = EntityContext.With(partition: string.IsNullOrWhiteSpace(request.Set) ? null : request.Set);
            var repo = _dataService.GetRepository<TEntity, TKey>();
            context.Capabilities = Capabilities(repo);

            var hookContext = _hookPipeline.CreateContext(context);

            if (request.RouteId is not null)
            {
                var routeKey = CoerceKey(request.RouteId);
                if (!EqualityComparer<TKey>.Default.Equals(routeKey, default!)
                    && EqualityComparer<TKey>.Default.Equals(GetTypedId(request.Model), default!))
                {
                    if (EntityDescriptor.For<TEntity>().Identity is not { CanWrite: true } identity)
                    {
                        throw new InvalidOperationException($"Entity type '{typeof(TEntity).Name}' does not expose a writable id; a route-pinned write (PUT) is not supported for it.");
                    }
                    identity.Set(request.Model, routeKey);
                }
            }

            var (saved, answer) = await Write(context, "upsert", async () =>
            {
                var mutation = MutationConstraints(admitted);
                var id = GetTypedId(request.Model);
                var before = id is not null && !EqualityComparer<TKey>.Default.Equals(id, default!)
                    ? await Data<TEntity, TKey>.Get(id, context.CancellationToken)
                    : null;
                Prior(context, before, before is null ? "create" : "update");

                // SEC-0043 §3: replacing a row the caller cannot read is absent to it, before anything of the row is weighed.
                if (before is not null && !request.Insert
                    && !await WithinReadFloor(admitted, before, context.CancellationToken).ConfigureAwait(false))
                    return Ended(new EntityModelResult<TEntity>(context, null, null, Answers.Refused(context.User, Reason.Absent(Answers.Nothing))));

                // A write whose identity is a soft-deleted row would make it live again: that needs the Remove permission too.
                if (before is null && id is not null && !EqualityComparer<TKey>.Default.Equals(id, default!))
                {
                    var restore = await RestoreRefusal(context, id).ConfigureAwait(false);
                    if (restore.Denied is { } restoreDenied) return Ended(ModelDenied(context, restoreDenied));
                    if (restore.Absent)
                        return Ended(new EntityModelResult<TEntity>(context, null, null, Answers.Refused(context.User, Reason.Absent(Answers.Nothing))));
                }

                // SEC-0044: a declared insert is a create, so it sends back no stored value.
                if (await AdmitServerOwned(context, request.Model, request.Insert ? null : before).ConfigureAwait(false) is { } owned)
                    return Ended(new EntityModelResult<TEntity>(context, null, null, owned));

                var taken = request.Insert && before is not null;
                if (mutation.Create is not null && !taken)
                {
                    if (before is null)
                    {
                        mutation.Create.ApplyStamps(request.Model);
                    }
                    else
                    {
                        var constrain = mutation.Update!;
                        if (!PassesRequestPredicates(before, constrain.Filter))
                            return Ended(new EntityModelResult<TEntity>(context, null, null, Answers.Refused(context.User, Reason.Absent(Answers.Nothing))));
                        constrain.ApplyStamps(request.Model);
                    }
                }

                if (EntityDescriptor.For<TEntity>().Version is { } vt)
                {
                    if (request.ExpectedVersion is { } expectedVersion)
                    {
                        var currentVersion = before is null ? null : vt.Get(before);
                        if (before is null || !Equals(currentVersion, expectedVersion))
                        {
                            return Ended(new EntityModelResult<TEntity>(context, null, null, VersionMismatch(expectedVersion, currentVersion)));
                        }
                        vt.Set(request.Model, expectedVersion);
                    }
                    else if (before is not null && IsInitialVersion(vt, vt.Get(request.Model)))
                    {
                        vt.Set(request.Model, vt.Get(before));
                    }
                }

                var requiresInsert = (request.Insert || mutation.Create is not null) && before is null;
                if (requiresInsert && (repo is not IInsertOnlyRepository<TEntity, TKey> ||
                    !DataCapabilities.For(repo, repo.GetType().Name).InsertOnly))
                    return Ended(new EntityModelResult<TEntity>(context, null, null, InsertUnsupported()));

                if (!await _hookPipeline.BeforeSave(hookContext, request.Model))
                    return await Stopped(context, hookContext);
                if (taken)
                    return Ended(new EntityModelResult<TEntity>(context, null, null, await InsertConflict(admitted, context, id!)));

                if (request.DryRun)
                {
                    context.Items[EntityMutationProbe.DryRunKey] = true;
                    ApplyViewHeader(context, request.Accept);
                    CopyHookHeaders(context, hookContext);
                    return Ended(new EntityModelResult<TEntity>(context, request.Model, request.Model));
                }

                TEntity written;
                if (requiresInsert)
                {
                    var inserted = await ((IInsertOnlyRepository<TEntity, TKey>)repo).Insert(request.Model, context.CancellationToken);
                    if (inserted.Outcome == MutationOutcome.Conflict)
                        return Ended(new EntityModelResult<TEntity>(context, null, null, await InsertConflict(admitted, context, GetTypedId(request.Model))));
                    written = inserted.Entity!;
                }
                else written = await request.Model.Upsert<TEntity, TKey>(context.CancellationToken);
                await AuditMutation(context, EntityAuthorizeActions.Write, GetTypedId(written)?.ToString() ?? "").ConfigureAwait(false);

                if (!await _hookPipeline.AfterSave(hookContext, written))
                    return await Stopped(context, hookContext);
                return Saved(written);
            });
            return answer ?? await Emitted(context, hookContext, saved!, request.Accept);
        }

        public async Task<EntityEndpointResult> UpsertMany(EntityUpsertManyRequest<TEntity> request)
        {
            var context = request.Context;
            context.Operation = EntityEndpointOperationKind.UpsertMany;
            var admission = await Judge(context, EntityAuthorizeActions.Write).ConfigureAwait(false);
            if (admission.Decision is { } denied) return Denied(context, denied);
            var admitted = admission.Admitted!;
            if (await AdmitFields(context, fields => fields.DemandReplacement()) is { } fieldDenied)
                return new EntityEndpointResult(context, null, fieldDenied);
            await AnnotateAccess(context).ConfigureAwait(false);
            var repo = _dataService.GetRepository<TEntity, TKey>();
            context.Capabilities = Capabilities(repo);

            var hookContext = _hookPipeline.CreateContext(context);

            var list = request.Models.ToList();
            if (list.Count == 0)
            {
                return new EntityEndpointResult(context, null, Answers.Refused(context.User, Reason.Invalid("At least one item is required.")));
            }
            if (list.Any(m => m is null))
            {
                return new EntityEndpointResult(context, null, Answers.Refused(context.User, Reason.Invalid("Null items are not allowed.")));
            }

            if (await VariantRefusal(context, list).ConfigureAwait(false) is { } variantDenied)
                return Denied(context, variantDenied);

            using var _ = EntityContext.With(partition: string.IsNullOrWhiteSpace(request.Set) ? null : request.Set);

            var reconcileOwned = await HasServerOwned(context).ConfigureAwait(false);
            return await WriteBatch(context, "upsertMany", async () =>
            {
                // A batch item whose identity is a soft-deleted row would make it live again: that needs the Remove permission too.
                if (EntityDescriptor.For<TEntity>().IsSoftDelete)
                {
                    foreach (var model in list)
                    {
                        var id = GetTypedId(model);
                        if (id is null || EqualityComparer<TKey>.Default.Equals(id, default!)) continue;
                        var restore = await RestoreRefusal(context, id).ConfigureAwait(false);
                        if (restore.Denied is { } restoreDenied) return Ended(Denied(context, restoreDenied));
                        if (restore.Absent)
                            return Ended(new EntityEndpointResult(context, null, Answers.Refused(context.User, Reason.Absent(Answers.Nothing))));
                    }
                }

                // SEC-0043 §3: a batch that would replace a row the caller cannot read is refused whole, before any item is weighed.
                if (admitted.ReadFloor is not null)
                {
                    foreach (var model in list)
                    {
                        var id = GetTypedId(model);
                        var stored = id is not null && !EqualityComparer<TKey>.Default.Equals(id, default!)
                            ? await Data<TEntity, TKey>.Get(id, context.CancellationToken)
                            : null;
                        if (stored is not null && !await WithinReadFloor(admitted, stored, context.CancellationToken).ConfigureAwait(false))
                            return Ended(new EntityEndpointResult(context, null, Answers.Refused(context.User, Reason.Absent(Answers.Nothing))));
                    }
                }

                if (reconcileOwned)
                {
                    // SEC-0044: each item keeps the server-owned members its stored row holds.
                    foreach (var model in list)
                    {
                        var id = GetTypedId(model);
                        var stored = id is not null && !EqualityComparer<TKey>.Default.Equals(id, default!)
                            ? await Data<TEntity, TKey>.Get(id, context.CancellationToken)
                            : null;
                        if (await AdmitServerOwned(context, model, stored).ConfigureAwait(false) is { } owned)
                            return Ended(new EntityEndpointResult(context, null, owned));
                    }
                }

                var mutation = MutationConstraints(admitted);
                if (mutation.Create is not null)
                {
                    var containsCreate = false;
                    foreach (var model in list)
                    {
                        var id = GetTypedId(model);
                        var before = id is not null && !EqualityComparer<TKey>.Default.Equals(id, default!)
                            ? await Data<TEntity, TKey>.Get(id, context.CancellationToken)
                            : null;
                        if (before is null)
                        {
                            containsCreate = true;
                            mutation.Create.ApplyStamps(model);
                        }
                        else
                        {
                            var constrain = mutation.Update!;
                            if (!PassesRequestPredicates(before, constrain.Filter))
                                return Ended(new EntityEndpointResult(context, null, Answers.Refused(context.User, Reason.Absent(Answers.Nothing))));
                            constrain.ApplyStamps(model);
                        }
                    }
                    if (containsCreate)
                        return Ended(new EntityEndpointResult(context, null, new Problem(
                            StatusCodes.Status501NotImplemented,
                            "Constrained bulk requests containing new or unavailable identities require atomic mixed writes. Submit creates individually.",
                            KoanWebConstants.Codes.Mutation.BulkCreateUnsupported).ToResult()));
                }

                foreach (var model in list)
                {
                    if (!await _hookPipeline.BeforeSave(hookContext, model))
                        return await StoppedBatch(context, hookContext);
                }

                if (request.DryRun)
                {
                    context.Items[EntityMutationProbe.DryRunKey] = true;
                    context.Items[EntityMutationProbe.OperationKey] = "upsertMany";
                    context.Items[EntityMutationProbe.AffectedCountKey] = list.Count;
                    CopyHookHeaders(context, hookContext);
                    return Ended(new EntityEndpointResult(context, new { wouldUpsert = list.Count }));
                }

                var upserted = await Data<TEntity, TKey>.UpsertMany(list, context.CancellationToken);
                await AuditMutation(context, EntityAuthorizeActions.Write, "").ConfigureAwait(false);

                foreach (var model in list)
                {
                    if (!await _hookPipeline.AfterSave(hookContext, model))
                        return await StoppedBatch(context, hookContext);
                }

                context.Headers["Koan-Write-Capabilities"] = WriteCapabilitiesHeader(repo);
                CopyHookHeaders(context, hookContext);
                return Stands(new EntityEndpointResult(context, new { upserted }));
            });
        }

        public async Task<EntityModelResult<TEntity>> Delete(EntityDeleteRequest request)
        {
            var context = request.Context;
            context.Operation = EntityEndpointOperationKind.Delete;
            if (request.ExpectedVersion is not null) context.Items[IfMatchSuppliedKey] = true;
            var admission = await Judge(context, EntityAuthorizeActions.Remove).ConfigureAwait(false);
            if (admission.Decision is { } denied) return ModelDenied(context, denied);
            await AnnotateAccess(context).ConfigureAwait(false);
            var repo = _dataService.GetRepository<TEntity, TKey>();
            context.Capabilities = Capabilities(repo);

            var key = CoerceKey(request.Id);
            var hookContext = _hookPipeline.CreateContext(context);
            var bound = admission.Admitted!.RemoveBound;

            using var _ = EntityContext.With(partition: string.IsNullOrWhiteSpace(request.Set) ? null : request.Set);
            var (deleted, answer) = await Write(context, "delete", async () =>
            {
                var model = (await RowsInBound([key], bound, context.CancellationToken)).SingleOrDefault();
                if (model is null)
                    return Ended(new EntityModelResult<TEntity>(context, null, null, Answers.Refused(context.User, Reason.Absent(Answers.Nothing))));

                var effectiveBound = bound;
                if (request.ExpectedVersion is { } expectedVersion && EntityDescriptor.For<TEntity>().Version is { } vt)
                {
                    var currentVersion = vt.Get(model);
                    if (!Equals(currentVersion, expectedVersion))
                        return Ended(new EntityModelResult<TEntity>(context, null, null, VersionMismatch(expectedVersion, currentVersion)));
                    effectiveBound = Filter.And(bound, Filter.Eq(vt.Name, expectedVersion));
                }

                Prior(context, model, "delete");

                if (!await _hookPipeline.BeforeDelete(hookContext, model))
                    return await Stopped(context, hookContext);

                if (request.DryRun)
                {
                    context.Items[EntityMutationProbe.DryRunKey] = true;
                    ApplyViewHeader(context, request.Accept);
                    CopyHookHeaders(context, hookContext);
                    return Ended(new EntityModelResult<TEntity>(context, model, model));
                }

                if (!await DeleteWithin(key, effectiveBound, context.CancellationToken))
                {
                    return Ended(new EntityModelResult<TEntity>(context, null, null,
                        request.ExpectedVersion is { } ev
                            ? VersionMismatch(ev, null)
                            : Answers.Refused(context.User, Reason.Absent(Answers.Nothing))));
                }
                await AuditMutation(context, EntityAuthorizeActions.Remove, key.ToString() ?? "").ConfigureAwait(false);
                if (!await _hookPipeline.AfterDelete(hookContext, model))
                    return await Stopped(context, hookContext);
                return Saved(model);
            });
            return answer ?? await Emitted(context, hookContext, deleted!, request.Accept);
        }

        public async Task<EntityEndpointResult> DeleteMany(EntityDeleteManyRequest request)
        {
            var context = request.Context;
            context.Operation = EntityEndpointOperationKind.DeleteMany;
            var admission = await Judge(context, EntityAuthorizeActions.Remove).ConfigureAwait(false);
            if (admission.Decision is { } denied) return Denied(context, denied);
            await AnnotateAccess(context).ConfigureAwait(false);
            var repo = _dataService.GetRepository<TEntity, TKey>();
            context.Headers["Koan-Write-Capabilities"] = WriteCapabilitiesHeader(repo);

            using var _ = EntityContext.With(partition: string.IsNullOrWhiteSpace(request.Set) ? null : request.Set);
            var admitted = admission.Admitted!;
            var accessor = admitted.Accessor;
            var bound = admitted.RemoveBound;
            var hooked = RaisesDeleteHooks(context);
            var hookContext = _hookPipeline.CreateContext(context);
            return await WriteBatch(context, "deleteMany", async () =>
            {
                IReadOnlyCollection<TKey> targets = request.Ids is null
                    ? []
                    : request.Ids.Select(CoerceKey).ToList();
                var rows = new List<TEntity>();
                if ((accessor is not null || hooked) && targets.Count > 0)
                {
                    rows = await RowsInBound(targets, bound, context.CancellationToken);
                    targets = rows.Select(GetTypedId).ToList();
                }

                if (hooked && !await BeforeDeleteAll(hookContext, rows))
                    return await StoppedBatch(context, hookContext);

                if (request.DryRun)
                {
                    context.Items[EntityMutationProbe.DryRunKey] = true;
                    context.Items[EntityMutationProbe.OperationKey] = "deleteMany";
                    context.Items[EntityMutationProbe.AffectedCountKey] = targets.Count;
                    return Ended(new EntityEndpointResult(context, new { wouldDelete = targets.Count }));
                }

                var deleted = await DeleteManyWithin(targets, bound, context.CancellationToken);
                await AuditMutation(context, EntityAuthorizeActions.Remove, "").ConfigureAwait(false);
                if (hooked && !await AfterDeleteAll(hookContext, rows))
                    return await StoppedBatch(context, hookContext);
                CopyHookHeaders(context, hookContext);
                return Stands(new EntityEndpointResult(context, new { deleted }));
            });
        }

        public async Task<EntityEndpointResult> DeleteByQuery(EntityDeleteByQueryRequest request)
        {
            request.Context.Operation = EntityEndpointOperationKind.DeleteByQuery;
            var admission = await Judge(request.Context, EntityAuthorizeActions.Remove).ConfigureAwait(false);
            if (admission.Decision is { } denied) return Denied(request.Context, denied);
            await AnnotateAccess(request.Context).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(request.Query))
            {
                return new EntityEndpointResult(request.Context, null, Answers.Refused(request.Context.User, Reason.Invalid("q", "Query parameter 'q' is required.")));
            }

            using var _ = EntityContext.With(partition: string.IsNullOrWhiteSpace(request.Set) ? null : request.Set);

            Filter filter;
            try
            {
                filter = JsonFilterParser.Parse<TEntity>(request.Query);
            }
            catch (Exception ex) when (ex is FilterParseException or InvalidFilterFieldException)
            {
                return new EntityEndpointResult(request.Context, null, Answers.Refused(request.Context.User, Reason.Invalid(ex.Message)));
            }

            if (await AdmitFields(request.Context, fields => fields.DemandFilter(filter)) is { } fieldDenied)
                return new EntityEndpointResult(request.Context, null, fieldDenied);

            var bound = admission.Admitted!.RemoveBound;
            if (bound is not null)
            {
                filter = Filter.And(filter, bound) ?? filter;
            }

            var hooked = RaisesDeleteHooks(request.Context);
            var hookContext = _hookPipeline.CreateContext(request.Context);
            return await WriteBatch(request.Context, "deleteByQuery", async () =>
            {
                var items = await Data<TEntity, TKey>.All(QueryDefinition.All.Where(filter), request.Context.CancellationToken);
                var ids = items.Select(GetTypedId).ToList();
                if (hooked && !await BeforeDeleteAll(hookContext, items))
                    return await StoppedBatch(request.Context, hookContext);

                if (request.DryRun)
                {
                    request.Context.Items[EntityMutationProbe.DryRunKey] = true;
                    request.Context.Items[EntityMutationProbe.OperationKey] = "deleteByQuery";
                    request.Context.Items[EntityMutationProbe.AffectedCountKey] = ids.Count;
                    return Ended(new EntityEndpointResult(request.Context, new { wouldDelete = ids.Count }));
                }

                if (ids.Count == 0) return Ended(new EntityEndpointResult(request.Context, new { deleted = 0 }));
                var removedByPredicate = await DeleteManyWithin(ids, bound, request.Context.CancellationToken);
                await AuditMutation(request.Context, EntityAuthorizeActions.Remove, "").ConfigureAwait(false);
                if (hooked && !await AfterDeleteAll(hookContext, items))
                    return await StoppedBatch(request.Context, hookContext);
                CopyHookHeaders(request.Context, hookContext);
                return Stands(new EntityEndpointResult(request.Context, new { deleted = removedByPredicate }));
            });
        }

        public async Task<EntityEndpointResult> DeleteAll(EntityDeleteAllRequest request)
        {
            request.Context.Operation = EntityEndpointOperationKind.DeleteAll;
            var admission = await Judge(request.Context, EntityAuthorizeActions.Remove).ConfigureAwait(false);
            if (admission.Decision is { } denied) return Denied(request.Context, denied);
            await AnnotateAccess(request.Context).ConfigureAwait(false);
            using var _ = EntityContext.With(partition: string.IsNullOrWhiteSpace(request.Set) ? null : request.Set);

            var bound = admission.Admitted!.RemoveBound;
            var hooked = RaisesDeleteHooks(request.Context);
            if (bound is null && !hooked && request.DryRun)
            {
                request.Context.Items[EntityMutationProbe.DryRunKey] = true;
                request.Context.Items[EntityMutationProbe.OperationKey] = "deleteAll";
                return new EntityEndpointResult(request.Context, new { wouldDeleteAll = true });
            }

            var hookContext = _hookPipeline.CreateContext(request.Context);
            return await WriteBatch(request.Context, "deleteAll", async () =>
            {
                if (bound is null && !hooked)
                {
                    var deleted = await Data<TEntity, TKey>.RemoveAll(RemoveStrategy.Optimized, request.Context.CancellationToken);
                    await AuditMutation(request.Context, EntityAuthorizeActions.Remove, "").ConfigureAwait(false);
                    return Stands(new EntityEndpointResult(request.Context, new { deleted }));
                }

                var rows = await Data<TEntity, TKey>.All(QueryDefinition.All.Where(bound), request.Context.CancellationToken);
                var ids = rows.Select(GetTypedId).ToList();
                if (hooked && !await BeforeDeleteAll(hookContext, rows))
                    return await StoppedBatch(request.Context, hookContext);
                if (request.DryRun)
                {
                    request.Context.Items[EntityMutationProbe.DryRunKey] = true;
                    request.Context.Items[EntityMutationProbe.OperationKey] = "deleteAll";
                    request.Context.Items[EntityMutationProbe.AffectedCountKey] = ids.Count;
                    return Ended(new EntityEndpointResult(request.Context, new { wouldDelete = ids.Count }));
                }
                var deletedBounded = ids.Count == 0 ? 0 : await DeleteManyWithin(ids, bound, request.Context.CancellationToken);
                await AuditMutation(request.Context, EntityAuthorizeActions.Remove, "").ConfigureAwait(false);
                if (hooked && !await AfterDeleteAll(hookContext, rows))
                    return await StoppedBatch(request.Context, hookContext);
                CopyHookHeaders(request.Context, hookContext);
                return Stands(new EntityEndpointResult(request.Context, new { deleted = deletedBounded }));
            });
        }

        public async Task<EntityModelResult<TEntity>> Patch(EntityPatchRequest<TEntity> request)
        {
            var context = request.Context;
            context.Operation = EntityEndpointOperationKind.Patch;
            if (request.ExpectedVersion is not null) context.Items[IfMatchSuppliedKey] = true;
            var admission = await Judge(context, EntityAuthorizeActions.Write).ConfigureAwait(false);
            if (admission.Decision is { } denied) return ModelDenied(context, denied);
            var admitted = admission.Admitted!;
            if (await AdmitFields(context, fields =>
            {
                if (request.Patch is IReadOnlyList<PatchOp> ops)
                    fields.DemandPatch(ops);
                else if (request.Patch is PatchPayload<TKey> payload)
                    fields.DemandPatch(payload.Ops);
                else if (request.Patch is System.Text.Json.Nodes.JsonNode or System.Text.Json.JsonElement or System.Text.Json.JsonDocument
                         || (request.Patch is null && request.Kind is EntityPatchKind.MergePatch7386 or EntityPatchKind.PartialJson))
                    Admit(fields, request.Writes);
                else throw new NotSupportedException("Field access requires a supported typed patch document.");
            }) is { } fieldDenied) return new EntityModelResult<TEntity>(context, null, null, fieldDenied);
            await AnnotateAccess(context).ConfigureAwait(false);
            var repo = _dataService.GetRepository<TEntity, TKey>();
            context.Capabilities = Capabilities(repo);

            var key = CoerceKey(request.Id);
            var hookContext = _hookPipeline.CreateContext(context);
            var constrain = admitted.Constraint(AccessAction.Update);

            try
            {
                if (!await _hookPipeline.BeforePatch(hookContext, key.ToString() ?? "", request.Patch!))
                    return await ModelShortCircuit(context, hookContext);
            }
            catch (Exception refusal) when (refusal is Refusal or EntityLifecycleCancelledException or UniqueValueConflictException)
            {
                return new EntityModelResult<TEntity>(context, null, null, Refusing(context, refusal));
            }

            using var _ = EntityContext.With(partition: string.IsNullOrWhiteSpace(request.Set) ? null : request.Set);
            var (saved, answer) = await Write(context, "patch", async () =>
            {
                var original = await Data<TEntity, TKey>.Get(key, context.CancellationToken);
                if (original is null)
                    return Ended(new EntityModelResult<TEntity>(context, null, null, Answers.Refused(context.User, Reason.Absent(Answers.Nothing))));

                if (constrain is not null && !PassesRequestPredicates(original, constrain.Filter))
                    return Ended(new EntityModelResult<TEntity>(context, null, null, Answers.Refused(context.User, Reason.Absent(Answers.Nothing))));

                // SEC-0043 §3: a patch reaches only a row the caller's read constraint lets it see.
                if (!await WithinReadFloor(admitted, original, context.CancellationToken).ConfigureAwait(false))
                    return Ended(new EntityModelResult<TEntity>(context, null, null, Answers.Refused(context.User, Reason.Absent(Answers.Nothing))));

                if (request.ExpectedVersion is { } expectedVersion && EntityDescriptor.For<TEntity>().Version is { } vtBefore)
                {
                    var currentVersion = vtBefore.Get(original);
                    if (!Equals(currentVersion, expectedVersion))
                        return Ended(new EntityModelResult<TEntity>(context, null, null, VersionMismatch(expectedVersion, currentVersion)));
                }

                TEntity working;
                if (request.Patch is IReadOnlyList<PatchOp> ops)
                {
                    var payload = new PatchPayload<TKey>(key, request.Set, null, "json-patch", ops, request.Options);
                    try
                    {
                        working = Koan.Data.Core.Patch.PatchOpsExecutor.ApplyToCopy(original, payload);
                    }
                    catch (Exception ex) when (ex is System.Text.Json.JsonException
                                                   or System.IO.InvalidDataException
                                                   or InvalidOperationException
                                                   or ArgumentException)
                    {
                        return Ended(new EntityModelResult<TEntity>(context, null, null,
                            new Problem(StatusCodes.Status422UnprocessableEntity, ex.Message).ToResult()));
                    }
                }
                else if (request.Patch is PatchPayload<TKey> explicitPayload)
                {
                    try
                    {
                        working = Koan.Data.Core.Patch.PatchOpsExecutor.ApplyToCopy(original, explicitPayload);
                    }
                    catch (Exception ex) when (ex is System.Text.Json.JsonException
                                                   or System.IO.InvalidDataException
                                                   or InvalidOperationException
                                                   or ArgumentException)
                    {
                        return Ended(new EntityModelResult<TEntity>(context, null, null,
                            new Problem(StatusCodes.Status422UnprocessableEntity, ex.Message).ToResult()));
                    }
                }
                else if (request.Patch is System.Text.Json.Nodes.JsonNode or System.Text.Json.JsonElement or System.Text.Json.JsonDocument
                         || (request.Patch is null && request.Kind is EntityPatchKind.MergePatch7386 or EntityPatchKind.PartialJson))
                {
                    System.Text.Json.Nodes.JsonNode? jn = request.Patch switch
                    {
                        System.Text.Json.Nodes.JsonNode node => node,
                        System.Text.Json.JsonElement el => System.Text.Json.Nodes.JsonNode.Parse(el.GetRawText()),
                        System.Text.Json.JsonDocument doc => System.Text.Json.Nodes.JsonNode.Parse(doc.RootElement.GetRawText()),
                        _ => null
                    };
                    if (jn is null)
                    {
                        return Ended(new EntityModelResult<TEntity>(context, null, null,
                            new Problem(StatusCodes.Status422UnprocessableEntity, "Patch payload must be an object.").ToResult()));
                    }

                    var opts = context.HttpContext?.RequestServices.GetService(typeof(Microsoft.Extensions.Options.IOptions<Koan.Web.Options.KoanWebOptions>)) as Microsoft.Extensions.Options.IOptions<Koan.Web.Options.KoanWebOptions>;
                    var mergePolicy = request.Options?.MergeNulls
                                      ?? opts?.Value.MergePatchNullsForNonNullable
                                      ?? MergePatchNullPolicy.SetDefault;
                    var partialPolicy = request.Options?.PartialNulls
                                        ?? opts?.Value.PartialJsonNulls
                                        ?? PartialJsonNullPolicy.SetNull;
                    try
                    {
                        working = request.Kind == EntityPatchKind.MergePatch7386
                            ? new Koan.Data.Core.Patch.MergePatchApplicator<TEntity>(jn, mergePolicy).ApplyToCopy(original)
                            : new Koan.Data.Core.Patch.PartialJsonApplicator<TEntity>(jn, partialPolicy).ApplyToCopy(original);
                    }
                    catch (Exception ex) when (ex is System.Text.Json.JsonException
                                                   or System.IO.InvalidDataException
                                                   or InvalidOperationException
                                                   or ArgumentException)
                    {
                        return Ended(new EntityModelResult<TEntity>(context, null, null,
                            new Problem(StatusCodes.Status422UnprocessableEntity, ex.Message).ToResult()));
                    }
                }
                else
                {
                    return Ended(new EntityModelResult<TEntity>(context, null, null, Answers.Refused(context.User, Reason.Invalid("Unsupported patch payload."))));
                }

                var newId = EntityDescriptor.For<TEntity>().GetId(working);
                if (newId is not null && !Equals(newId, key))
                    return Ended(new EntityModelResult<TEntity>(context, null, null,
                        Answers.Refused(context.User, Reason.Conflict(KoanWebConstants.Codes.Patch.IdMismatch, "Route id does not match payload id."))));

                // SEC-0044: a patch moves no server-owned member (a state member moves through its transition).
                if (await AdmitServerOwned(context, working, original).ConfigureAwait(false) is { } owned)
                    return Ended(new EntityModelResult<TEntity>(context, null, null, owned));

                if (request.ExpectedVersion is { } expectedAfter && EntityDescriptor.For<TEntity>().Version is { } vtAfter)
                {
                    var workingVersion = vtAfter.Get(working);
                    if (!Equals(workingVersion, expectedAfter))
                        return Ended(new EntityModelResult<TEntity>(context, null, null, VersionMismatch(expectedAfter, workingVersion)));
                    vtAfter.Set(working, expectedAfter);
                }

                constrain?.ApplyStamps(working);

                Prior(context, original, "update");
                if (!await _hookPipeline.BeforeSave(hookContext, working))
                    return await Stopped(context, hookContext);

                if (request.DryRun)
                {
                    context.Items[EntityMutationProbe.DryRunKey] = true;
                    ApplyViewHeader(context, request.Accept);
                    CopyHookHeaders(context, hookContext);
                    return Ended(new EntityModelResult<TEntity>(context, working, working));
                }

                var written = await working.Upsert<TEntity, TKey>(context.CancellationToken);
                await AuditMutation(context, EntityAuthorizeActions.Write, key.ToString() ?? "").ConfigureAwait(false);
                if (!await _hookPipeline.AfterPatch(hookContext, written))
                    return await Stopped(context, hookContext);
                return Saved(written);
            });
            return answer ?? await Emitted(context, hookContext, saved!, request.Accept);
        }

        public async Task<EntityModelResult<TEntity>> Transition(EntityTransitionRequest<TEntity> request)
        {
            var context = request.Context;
            context.Operation = EntityEndpointOperationKind.Transition;
            if (request.ExpectedVersion is not null) context.Items[IfMatchSuppliedKey] = true;

            if (string.IsNullOrWhiteSpace(request.Verb))
            {
                return new EntityModelResult<TEntity>(context, null, null,
                    Answers.Refused(context.User, Reason.Invalid("verb", "State transition verb is required.")));
            }

            // O17: the one access decision of a transition, which Entity.Transition(user) asks as well.
            var gate = EntityTransitionGate<TEntity>.For(context, _authorize, request.Verb);
            var matchingTransitions = gate.Matching;

            if (matchingTransitions.Count == 0)
            {
                return new EntityModelResult<TEntity>(context, null, null,
                    Answers.Refused(context.User, Reason.Invalid("verb", $"State transition '{request.Verb}' is not declared on '{typeof(TEntity).Name}'.")));
            }

            if (await gate.Admit().ConfigureAwait(false) is { } denied)
                return ModelDenied(context, denied);
            // The transition gate decided the write on this request, so the entity gate answers from it.
            var writeAdmission = await Judge(context, EntityAuthorizeActions.Write).ConfigureAwait(false);
            if (writeAdmission.Decision is { } writeDenied) return ModelDenied(context, writeDenied);
            var admitted = writeAdmission.Admitted!;

            if (request.Body is { Count: > 0 } bodyObj)
            {
                if (await AdmitFields(context, fields =>
                {
                    foreach (var kv in bodyObj) fields.DemandWritePath(kv.Key);
                }).ConfigureAwait(false) is { } fieldDenied)
                    return new EntityModelResult<TEntity>(context, null, null, fieldDenied);
            }

            await AnnotateAccess(context).ConfigureAwait(false);
            var repo = _dataService.GetRepository<TEntity, TKey>();
            context.Capabilities = Capabilities(repo);

            var key = CoerceKey(request.Id);
            var hookContext = _hookPipeline.CreateContext(context);
            var constrain = gate.Constraint;

            using var _ = EntityContext.With(partition: string.IsNullOrWhiteSpace(request.Set) ? null : request.Set);
            var (saved, answer) = await Write(context, $"transition:{request.Verb}", async () =>
            {
                var original = await Data<TEntity, TKey>.Get(key, context.CancellationToken);
                if (original is null)
                    return Ended(new EntityModelResult<TEntity>(context, null, null, Answers.Refused(context.User, Reason.Absent(Answers.Nothing))));

                if (!gate.Reaches(original)
                    || !await WithinReadFloor(admitted, original, context.CancellationToken).ConfigureAwait(false))
                    return Ended(new EntityModelResult<TEntity>(context, null, null, Answers.Refused(context.User, Reason.Absent(Answers.Nothing))));

                if (await gate.AdmitRow(original).ConfigureAwait(false) is { } rowDenied)
                    return Ended(ModelDenied(context, rowDenied));

                if (request.ExpectedVersion is { } expectedVersion && EntityDescriptor.For<TEntity>().Version is { } vtBefore)
                {
                    var currentVersion = vtBefore.Get(original);
                    if (!Equals(currentVersion, expectedVersion))
                        return Ended(new EntityModelResult<TEntity>(context, null, null, VersionMismatch(expectedVersion, currentVersion)));
                }

                IEntityStateMachineMetadata? matchedMachine = null;
                EntityTransitionInfo? rule = null;
                object? fromState = null;
                foreach (var candidate in matchingTransitions.Select(x => x.Machine).Distinct())
                {
                    var state = candidate.ReadStateBoxed(original);
                    var matched = candidate.MatchTransition(request.Verb, state);
                    if (matched is not null)
                    {
                        matchedMachine = candidate;
                        rule = matched;
                        fromState = state;
                        break;
                    }
                }

                if (matchedMachine is null || rule is null)
                {
                    var currentState = matchingTransitions[0].Machine.ReadStateBoxed(original);
                    throw new Refusal(Reason.Conflict(
                        Koan.Data.Core.Infrastructure.Constants.Lifecycle.Transition,
                        $"Cannot apply '{request.Verb}' from current state '{currentState}'."));
                }

                if (await gate.AdmitRule(original, rule).ConfigureAwait(false) is { } ruleDenied)
                    return Ended(ModelDenied(context, ruleDenied));

                TEntity working;
                var opts = context.HttpContext?.RequestServices.GetService(typeof(Microsoft.Extensions.Options.IOptions<Koan.Web.Options.KoanWebOptions>)) as Microsoft.Extensions.Options.IOptions<Koan.Web.Options.KoanWebOptions>;
                var partialPolicy = opts?.Value.PartialJsonNulls ?? PartialJsonNullPolicy.SetNull;
                try
                {
                    var patchNode = request.Body ?? new System.Text.Json.Nodes.JsonObject();
                    working = new Koan.Data.Core.Patch.PartialJsonApplicator<TEntity>(patchNode, partialPolicy).ApplyToCopy(original);
                }
                catch (Exception ex) when (ex is System.Text.Json.JsonException
                                               or System.IO.InvalidDataException
                                               or InvalidOperationException
                                               or ArgumentException)
                {
                    return Ended(new EntityModelResult<TEntity>(context, null, null,
                        new Problem(StatusCodes.Status422UnprocessableEntity, ex.Message).ToResult()));
                }

                var newId = EntityDescriptor.For<TEntity>().GetId(working);
                if (newId is not null && !Equals(newId, key))
                    return Ended(new EntityModelResult<TEntity>(context, null, null,
                        Answers.Refused(context.User, Reason.Conflict(KoanWebConstants.Codes.Patch.IdMismatch, "Route id does not match payload id."))));

                // SEC-0044: the transition's body moves no server-owned member; the transition itself sets the state below.
                if (await AdmitServerOwned(context, working, original).ConfigureAwait(false) is { } owned)
                    return Ended(new EntityModelResult<TEntity>(context, null, null, owned));

                if (request.ExpectedVersion is { } expectedAfter && EntityDescriptor.For<TEntity>().Version is { } vtAfter)
                {
                    var workingVersion = vtAfter.Get(working);
                    if (!Equals(workingVersion, expectedAfter))
                        return Ended(new EntityModelResult<TEntity>(context, null, null, VersionMismatch(expectedAfter, workingVersion)));
                    vtAfter.Set(working, expectedAfter);
                }

                constrain?.ApplyStamps(working);
                matchedMachine.ApplyStampBoxed(request.Verb, fromState, working);
                matchedMachine.WriteStateBoxed(working, rule.ToState);

                if (!matchedMachine.EvaluateGuardBoxed(request.Verb, fromState, working, out var guardMsg))
                {
                    throw new Refusal(Reason.Conflict(
                        Koan.Data.Core.Infrastructure.Constants.Lifecycle.Transition,
                        guardMsg ?? $"Transition '{request.Verb}' is blocked by a state guard."));
                }

                Prior(context, original, $"transition:{request.Verb}");
                if (!await _hookPipeline.BeforeSave(hookContext, working))
                    return await Stopped(context, hookContext);

                if (request.DryRun)
                {
                    context.Items[EntityMutationProbe.DryRunKey] = true;
                    ApplyViewHeader(context, request.Accept);
                    CopyHookHeaders(context, hookContext);
                    return Ended(new EntityModelResult<TEntity>(context, working, working));
                }

                TEntity written;
                if (EntityContext.CurrentTransaction is { IsHeld: true })
                {
                    // A held transaction serializes the read, the state check and the write (DATA-0184): today's path.
                    using (matchedMachine.EnterTransitionDispatch(request.Verb))
                    {
                        written = await working.Upsert<TEntity, TKey>(context.CancellationToken);
                    }
                }
                else
                {
                    var (casWritten, casAnswer) = await CompareAndSetTransition(
                        context, request, key, original, working, matchedMachine, fromState).ConfigureAwait(false);
                    if (casAnswer is not null) return Ended(casAnswer);
                    written = casWritten!;
                }
                await AuditMutation(context, $"transition:{request.Verb}", key.ToString() ?? "").ConfigureAwait(false);
                if (!await _hookPipeline.AfterSave(hookContext, written))
                    return await Stopped(context, hookContext);
                return Saved(written);
            });
            return answer ?? await Emitted(context, hookContext, saved!, request.Accept);
        }

        /// <summary>
        /// DATA-0184 (Decision B): outside a held transaction an HTTP or MCP transition is one compare-and-set, the same
        /// contract as the Entity verb. The prepared row replaces the stored one only while the stored row still has this
        /// identity, the from-state the transition was matched against and, for a <c>[Version]</c> Entity, the version
        /// it was read at; of concurrent callers exactly one wins and the rest answer 409 (<c>transition</c>), or 412 when
        /// the caller's <c>If-Match</c> no longer matches. A route with neither a held transaction nor conditional
        /// replacement refuses with 501 instead of racing through an unconditional upsert.
        /// </summary>
        private static async Task<(TEntity? Written, EntityModelResult<TEntity>? Answer)> CompareAndSetTransition(
            EntityRequestContext context,
            EntityTransitionRequest<TEntity> request,
            TKey key,
            TEntity original,
            TEntity working,
            IEntityStateMachineMetadata machine,
            object? fromState)
        {
            var operations = EntityOperations<TEntity>.Current;
            var versionToken = EntityDescriptor.For<TEntity>().Version;
            var originalVersion = versionToken?.Get(original);
            if (!EntityOperations<TEntity>.SupportsConditionalReplace)
                return await TransitionWithoutCompareAndSet(context, request, key, working, machine, fromState, versionToken, originalVersion).ConfigureAwait(false);

            var guard = TransitionGuard(key, machine.StatePropertyName, fromState, versionToken, originalVersion);
            // A conditional replace writes the row as given, so the transition advances the version itself, as Upsert would.
            if (versionToken is not null) versionToken.Set(working, NextVersion(versionToken, originalVersion));

            bool replaced;
            try
            {
                using (machine.EnterTransitionDispatch(request.Verb))
                {
                    replaced = await operations.ReplaceIf(working, guard, partition: null, context.CancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is EntityLifecycleCancelledException or Refusal && request.ExpectedVersion is not null && versionToken is not null)
            {
                if (await VersionMovedInStore(context, request, key, versionToken).ConfigureAwait(false) is { } movedBeforeCas)
                    return (null, movedBeforeCas);
                throw;
            }
            catch (NotSupportedException)
            {
                // The route offers conditional replacement but refuses this write (an active read or managed scope, an
                // Entity variant, a residual guard, a deferring scope). DATA-0184 limits the unconditional-upsert fallback
                // to the Entity verb; over HTTP and MCP the transition takes a write that stays safe, or refuses.
                versionToken?.Set(working, originalVersion);
                return await TransitionWithoutCompareAndSet(context, request, key, working, machine, fromState, versionToken, originalVersion).ConfigureAwait(false);
            }

            if (replaced) return (working, null);

            if (await VersionMovedInStore(context, request, key, versionToken).ConfigureAwait(false) is { } moved)
                return (null, moved);

            throw TransitionConflict(request.Verb, key);
        }

        /// <summary>
        /// DATA-0184 failure boundary for an HTTP or MCP transition the route cannot compare-and-set. The prepared row is
        /// written only where that write is still safe against concurrent callers, in this order: inside an uncommitted
        /// scope (the scope records the write and makes it durable at <c>Commit</c>); for a <c>[Version]</c> Entity read at
        /// a stored version (its upsert is itself a version compare-and-set that carries the read scope); under a held
        /// transaction on the Entity's own route, which serializes a re-read, the from-state check and the write. A route
        /// that offers none of them answers 501 instead of racing through an unconditional upsert.
        /// </summary>
        private static async Task<(TEntity? Written, EntityModelResult<TEntity>? Answer)> TransitionWithoutCompareAndSet(
            EntityRequestContext context,
            EntityTransitionRequest<TEntity> request,
            TKey key,
            TEntity working,
            IEntityStateMachineMetadata machine,
            object? fromState,
            EntityMember? versionToken,
            object? originalVersion)
        {
            // A versioned upsert is a conditional replace on the version, so it is safe only where the route offers one.
            if (EntityContext.UncommittedScope is not null
                || (versionToken is not null && EntityOperations<TEntity>.SupportsConditionalReplace && !IsInitialVersion(versionToken, originalVersion)))
            {
                return await UpsertTransition(context, request, key, working, machine, versionToken).ConfigureAwait(false);
            }

            if (EntityOperations<TEntity>.Hold(KoanWebConstants.Codes.Mutation.TransitionHold, context.CancellationToken) is not { } hold)
                return (null, new EntityModelResult<TEntity>(context, null, null, TransitionUnsupported()));

            using (await hold)
            {
                var stored = await Data<TEntity, TKey>.Get(key, context.CancellationToken).ConfigureAwait(false);
                if (stored is null || !Equals(machine.ReadStateBoxed(stored), fromState))
                {
                    if (VersionMoved(context, request, versionToken, stored) is { } moved)
                        return (null, moved);
                    throw TransitionConflict(request.Verb, key);
                }

                var (written, movedAnswer) = await UpsertTransition(context, request, key, working, machine, versionToken).ConfigureAwait(false);
                if (movedAnswer is not null) return (null, movedAnswer);
                await EntityContext.Commit(CancellationToken.None).ConfigureAwait(false);
                return (written, null);
            }
        }

        private static async Task<(TEntity? Written, EntityModelResult<TEntity>? Answer)> UpsertTransition(
            EntityRequestContext context,
            EntityTransitionRequest<TEntity> request,
            TKey key,
            TEntity working,
            IEntityStateMachineMetadata machine,
            EntityMember? versionToken)
        {
            try
            {
                using (machine.EnterTransitionDispatch(request.Verb))
                {
                    return (await working.Upsert<TEntity, TKey>(context.CancellationToken).ConfigureAwait(false), null);
                }
            }
            catch (Exception ex) when (ex is EntityLifecycleCancelledException or Refusal && request.ExpectedVersion is not null && versionToken is not null)
            {
                if (await VersionMovedInStore(context, request, key, versionToken).ConfigureAwait(false) is { } moved)
                    return (null, moved);
                throw;
            }
        }

        private static async Task<EntityModelResult<TEntity>?> VersionMovedInStore(
            EntityRequestContext context,
            EntityTransitionRequest<TEntity> request,
            TKey key,
            EntityMember? versionToken)
            => request.ExpectedVersion is not null && versionToken is not null
                ? VersionMoved(context, request, versionToken, await Data<TEntity, TKey>.Get(key, context.CancellationToken).ConfigureAwait(false))
                : null;

        // 412 rather than 409 when the caller pinned a version with If-Match and the stored row no longer carries it.
        private static EntityModelResult<TEntity>? VersionMoved(
            EntityRequestContext context,
            EntityTransitionRequest<TEntity> request,
            EntityMember? versionToken,
            TEntity? stored)
        {
            if (request.ExpectedVersion is not { } expected || versionToken is null) return null;
            var storedVersion = stored is null ? null : versionToken.Get(stored);
            if (Equals(storedVersion, expected)) return null;
            return new EntityModelResult<TEntity>(context, null, null, VersionMismatch(expected, storedVersion));
        }

        private static Refusal TransitionConflict(string verb, TKey key) => new(Reason.Conflict(
            Koan.Data.Core.Infrastructure.Constants.Lifecycle.Transition,
            $"Transition '{verb}' on {typeof(TEntity).Name} '{key}' conflicted with a concurrent update."));

        private static Expression<Func<TEntity, bool>> TransitionGuard(
            TKey key,
            string statePropertyName,
            object? fromState,
            EntityMember? versionToken,
            object? originalVersion)
        {
            var row = Expression.Parameter(typeof(TEntity), "e");
            Expression guard = Koan.Data.Core.EntityPredicate.Equal(
                Expression.Property(row, EntityDescriptor.For<TEntity>().Identity.Name),
                Expression.Constant(key, typeof(TKey)));
            guard = Expression.AndAlso(guard, ValueEquals(row, statePropertyName, fromState));
            if (versionToken is not null)
                guard = Expression.AndAlso(guard, ValueEquals(row, versionToken.Name, originalVersion));
            return Expression.Lambda<Func<TEntity, bool>>(guard, row);
        }

        private static BinaryExpression ValueEquals(ParameterExpression row, string propertyName, object? value)
        {
            var property = typeof(TEntity).GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException($"Property '{typeof(TEntity).Name}.{propertyName}' was not found.");
            Expression constant = value is null
                ? Expression.Constant(null, property.PropertyType)
                : Nullable.GetUnderlyingType(property.PropertyType) is { } underlying
                    ? Expression.Convert(Expression.Constant(value, underlying), property.PropertyType)
                    : Expression.Constant(value, property.PropertyType);
            return Koan.Data.Core.EntityPredicate.Equal(Expression.Property(row, property), constant);
        }

        // Mirrors the version advance of a [Version] upsert: integral tokens count from 1, text tokens take a fresh value.
        private static object NextVersion(EntityMember token, object? current)
        {
            if (token.ClrType == typeof(long) || token.ClrType == typeof(long?))
                return current is long l && l > 0 ? checked(l + 1L) : 1L;
            if (token.ClrType == typeof(int) || token.ClrType == typeof(int?))
                return current is int i && i > 0 ? checked(i + 1) : 1;
            return Guid.CreateVersion7().ToString("N");
        }

        private static IActionResult TransitionUnsupported() => new Problem(
            StatusCodes.Status501NotImplemented,
            $"The data route for '{typeof(TEntity).Name}' offers neither a held transaction nor conditional replacement, so a " +
            "state transition cannot be made safe against concurrent callers. Select a connector that supports one of them.",
            KoanWebConstants.Codes.Mutation.TransitionUnsupported).ToResult();

        private static bool IsInitialVersion(EntityMember token, object? value)
        {
            if (token.ClrType == typeof(long)) return value is not long l || l <= 0;
            if (token.ClrType == typeof(int)) return value is not int i || i <= 0;
            return value is not string s || string.IsNullOrEmpty(s);
        }

        private static IActionResult VersionMismatch(object expected, object? current)
            => new Problem(
                StatusCodes.Status412PreconditionFailed,
                current is null
                    ? $"Precondition failed for '{typeof(TEntity).Name}': expected version '{expected}', but no matching version exists."
                    : $"Precondition failed for '{typeof(TEntity).Name}': expected version '{expected}', actual '{current}'.",
                "concurrency").ToResult();

        private static bool PassesRequestPredicates(TEntity model, Filter? filter)
        {
            Filter.RequireRowOnly(filter, "Row ownership or visibility evaluation");
            return filter is null || InMemoryFilterEvaluator.Compile<TEntity>(filter)(model);
        }

        private static Func<bool> CaptureProjectionSources(EntityRequestContext context, QueryDefinition query,
            IReadOnlyList<TEntity> rows, EndpointReadProof<TEntity, TKey>? proof)
        {
            if (proof is not null) return () => proof.IsValid(context, rows);
            var selected = rows.ToArray();
            var identities = rows.Select(GetTypedId).ToArray();
            var request = EndpointReadProof<TEntity, TKey>.CaptureRequest(context, query);
            return () => request.IsRequestUnchanged(context)
                && rows.Count == selected.Length
                && selected.Select((row, index) => ReferenceEquals(row, rows[index])
                    && EqualityComparer<TKey>.Default.Equals(identities[index], GetTypedId(row))).All(same => same);
        }

        private static bool IsFlatProjection(QueryOptions options)
            => !options.WantsRelationships && (string.IsNullOrWhiteSpace(options.Shape)
                || string.Equals(options.Shape, "full", StringComparison.OrdinalIgnoreCase));

        private static void ApplyRelationshipRequest(QueryOptions options, string? with)
        {
            if (string.IsNullOrWhiteSpace(with)) return;
            var tokens = with.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (tokens.Length == 0) return;
            if (tokens.Any(static t => string.Equals(t, "all", StringComparison.OrdinalIgnoreCase)))
            {
                options.IncludeRelationships = true;
                options.RelationshipTargets = null;
                return;
            }
            options.RelationshipTargets = new HashSet<string>(tokens, StringComparer.OrdinalIgnoreCase);
        }

        private static IActionResult ProjectionShapeRejected() => Answers.Refused(
            (System.Security.Claims.ClaimsPrincipal?)null,
            Reason.Invalid("Source-bound projection supports flat collections. Remove map, dict, or relationship shaping from this request."));

        private static bool ProjectionKeySupported()
            => typeof(TKey) == typeof(string) || typeof(TKey) == typeof(Guid)
                || typeof(TKey) == typeof(byte) || typeof(TKey) == typeof(sbyte)
                || typeof(TKey) == typeof(short) || typeof(TKey) == typeof(ushort)
                || typeof(TKey) == typeof(int) || typeof(TKey) == typeof(uint)
                || typeof(TKey) == typeof(long) || typeof(TKey) == typeof(ulong);

        private static IActionResult ProjectionKeyRejected() => Answers.Refused(
            (System.Security.Claims.ClaimsPrincipal?)null,
            Reason.Invalid("Source-bound projection requires an immutable string, Guid, or integral identity. This key type is not supported."));

        private ObjectResult ProjectionFailed(EntityRequestContext context, Exception exception)
        {
            context.Items.Remove(AccessProjection.ManifestKey);
            context.Headers.Clear();
            _logger?.LogError(exception, "The collection projection for {Entity} failed before response emission.", typeof(TEntity).Name);
            return new Problem(
                StatusCodes.Status500InternalServerError,
                "Source-bound projection failed before response emission. No partial view was returned.",
                KoanWebConstants.Codes.Read.ProjectionFailed).ToResult();
        }

        private static IActionResult ReadEvidenceChanged(EntityRequestContext context)
        {
            context.Items.Remove(AccessProjection.ManifestKey);
            context.Headers.Clear();
            return new Problem(
                StatusCodes.Status400BadRequest,
                "The returned identities or their authorization scope changed after the query. Preserve queried objects and scope in read hooks, or issue a new governed read.",
                KoanWebConstants.Codes.Read.EvidenceChanged).ToResult();
        }

        private static IActionResult InsertUnsupported() => new Problem(
            StatusCodes.Status501NotImplemented,
            "This connector or identity shape cannot guarantee atomic insertion. Select a connector and identity shape that support insert-only writes.",
            KoanWebConstants.Codes.Mutation.InsertUnsupported).ToResult();

        private static async Task<IActionResult> InsertConflict(Admitted<TEntity> admitted, EntityRequestContext context, TKey id)
        {
            return (await RowsInBound([id], admitted.ReadFloor, context.CancellationToken)).Count > 0
                ? Answers.Refused(context.User, Reason.Conflict(KoanWebConstants.Codes.Mutation.IdTaken, "Something already has this id, so nothing was written."))
                : Answers.Refused(context.User, Reason.Absent(Answers.Nothing));
        }

        private static void Prior(EntityRequestContext context, TEntity? prior, string operation)
        {
            context.Items[EntityMutationProbe.BeforeKey] = prior;
            context.Items[EntityMutationProbe.OperationKey] = operation;
        }

        private readonly record struct Step<TResult>(TResult Result, bool Stands);

        private readonly record struct Written(TEntity? Row, EntityModelResult<TEntity>? Answer);

        private static Step<TResult> Stands<TResult>(TResult result) => new(result, true);

        private static Step<TResult> Ended<TResult>(TResult result) => new(result, false);

        private static Step<Written> Saved(TEntity row) => Stands(new Written(row, null));

        private static Step<Written> Ended(EntityModelResult<TEntity> answer) => Ended(new Written(default, answer));

        private static async Task<Step<Written>> Stopped(EntityRequestContext context, HookContext<TEntity> hookContext)
        {
            if (hookContext.ShortCircuitPayload is TEntity row)
            {
                hookContext.Resume();
                return Saved(row);
            }

            var answer = await ModelShortCircuit(context, hookContext);
            return new(new Written(default, answer), !IsDenial(answer.ShortCircuitPayload));
        }

        private static async Task<Step<EntityEndpointResult>> StoppedBatch(EntityRequestContext context, HookContext<TEntity> hookContext)
        {
            var answer = await ModelShortCircuit(context, hookContext);
            return new(answer, !IsDenial(answer.ShortCircuitPayload));
        }

        private static async Task<Written> Write(EntityRequestContext context, string operation, Func<Task<Step<Written>>> write)
            => await Hold(context, operation, write, refused => new Written(default, new EntityModelResult<TEntity>(context, null, null, refused)));

        private static Task<EntityEndpointResult> WriteBatch(EntityRequestContext context, string operation, Func<Task<Step<EntityEndpointResult>>> write)
            => Hold(context, operation, write, refused => new EntityEndpointResult(context, null, refused));

        private static async Task<TResult> Hold<TResult>(EntityRequestContext context, string operation, Func<Task<Step<TResult>>> write,
            Func<IActionResult, TResult> refused)
        {
            try
            {
                if (EntityContext.CurrentTransaction is not null)
                    return (await write().ConfigureAwait(false)).Result;

                if (Data<TEntity, TKey>.Hold($"{typeof(TEntity).Name}.{operation}", context.CancellationToken) is not { } hold)
                    return (await write().ConfigureAwait(false)).Result;
                IDisposable held;
                try
                {
                    held = await hold;
                }
                catch (Koan.Data.Core.Transactions.TransactionException)
                {
                    return refused(Answers.NeverRan(after => context.Headers[Microsoft.Net.Http.Headers.HeaderNames.RetryAfter] = after));
                }

                using (held)
                {
                    var step = await write().ConfigureAwait(false);
                    if (step.Stands) await EntityContext.Commit(CancellationToken.None).ConfigureAwait(false);
                    else await EntityContext.Rollback(CancellationToken.None).ConfigureAwait(false);
                    return step.Result;
                }
            }
            catch (Exception refusal) when (refusal is Refusal or EntityLifecycleCancelledException or UniqueValueConflictException or System.ComponentModel.DataAnnotations.ValidationException)
            {
                return refused(Refusing(context, refusal));
            }
        }

        private static IActionResult Refusing(EntityRequestContext context, Exception refusal) => refusal switch
        {
            Refusal refused when refused.Reason.Kind == ReasonKind.Conflict
                && string.Equals(refused.Reason.Word, "concurrency", StringComparison.Ordinal)
                && context.Items.ContainsKey(IfMatchSuppliedKey)
                => new Problem(StatusCodes.Status412PreconditionFailed, refused.Reason.Text, refused.Reason.Word).ToResult(),
            Refusal refused => Answers.Refused(context.User, refused.Reason),
            EntityLifecycleCancelledException cancelled => Answers.Refused(context.User, cancelled),
            UniqueValueConflictException conflict => Answers.Refused(
                context.User,
                Reason.Conflict(DataFailure.ProblemWord(conflict.Failure.Kind, conflict.Failure.DataKind), conflict.Message)),
            System.ComponentModel.DataAnnotations.ValidationException validation => new Problem(
                StatusCodes.Status422UnprocessableEntity,
                validation.Message,
                "invalid").ToResult(),
            _ => throw new ArgumentOutOfRangeException(nameof(refusal), refusal, "Only a refusal or a lifecycle cancellation is answered."),
        };

        private async Task<EntityModelResult<TEntity>> Emitted(EntityRequestContext context, HookContext<TEntity> hookContext, TEntity row, string? accept)
        {
            ApplyViewHeader(context, accept);
            var emit = await _hookPipeline.EmitModel(hookContext, row);
            if (hookContext.IsShortCircuited) return await ModelShortCircuit(context, hookContext);
            var payload = emit.replaced ? emit.payload : row;
            if (await AdmitFieldOutput(context, payload) is { } fieldOutputDenied)
                return new EntityModelResult<TEntity>(context, null, null, fieldOutputDenied);
            CopyHookHeaders(context, hookContext);
            return new EntityModelResult<TEntity>(context, row, payload);
        }

        private static DataCapabilities Capabilities(IDataRepository<TEntity, TKey> repo)
            => DataCapabilities.For(repo, repo.GetType().Name);

        private static string WriteCapabilitiesHeader(IDataRepository<TEntity, TKey> repo)
            => string.Join(", ", DataCapabilities.For(repo, repo.GetType().Name).WriteCapabilityIds());

        private static void CopyHookHeaders(EntityRequestContext context, HookContext<TEntity> hookContext)
        {
            foreach (var kv in hookContext.ResponseHeaders)
            {
                context.Headers[kv.Key] = kv.Value;
            }
        }

        private sealed class RepositoryQueryResult
        {
            public RepositoryQueryResult(IReadOnlyList<TEntity> items, long total, bool exceededLimit,
                IQueryReadEvidence? readEvidence = null)
            {
                Items = items;
                Total = total;
                ExceededSafetyLimit = exceededLimit;
                ReadEvidence = readEvidence;
            }

            public IReadOnlyList<TEntity> Items { get; }
            public long Total { get; }
            public bool ExceededSafetyLimit { get; }
            public IQueryReadEvidence? ReadEvidence { get; }
        }

        private static QueryDefinition FreezeReadQuery(QueryDefinition query, string? filterJson,
            bool ignoreCase, QueryOptions options)
        {
            options.Filter = Filter.Snapshot(options.Filter);
            var userFilter = string.IsNullOrWhiteSpace(filterJson) ? null
                : JsonFilterParser.Parse<TEntity>(filterJson, new FilterParseOptions { IgnoreCase = ignoreCase });
            return query with
            {
                Filter = Filter.Snapshot(Filter.And(userFilter, options.Filter)),
                Sort = query.Sort.ToArray()
            };
        }

        private const string FreeTextUnsupportedMessage =
            "q is not accepted on this endpoint: request text is never run as a provider query. Narrow the collection with " +
            "filter=<URL-encoded JSON> (for example filter={\"title\":{\"$contains\":\"milk\"}}) or POST the filter to /query. " +
            "To give q a meaning, convert it into a filter in an IRequestOptionsHook<TEntity> and clear Options.Q.";

        private const string FreeTextNotComposableMessage =
            "q is a provider-native query on this endpoint and cannot be combined with filter or a server-side constraint. " +
            "Send the narrowing in filter and drop q.";

        private sealed class FreeTextRefusedException(string code, string message) : Exception(message)
        {
            public string Code { get; } = code;
        }

        private static IActionResult TooLarge(int limit) => new Problem(
            StatusCodes.Status413PayloadTooLarge,
            $"This endpoint allows at most {limit} records without pagination.").ToResult();

        private static BadRequestObjectResult FreeTextRefused(FreeTextRefusedException refused)
            => new(new { code = refused.Code, message = refused.Message });

        private static async Task<RepositoryQueryResult> ContinueCollection(QueryDefinition query, KeysetRead keyset, EntityRequestContext context)
        {
            if (!string.IsNullOrWhiteSpace(context.Options.Q))
                throw new FreeTextRefusedException(KoanWebConstants.Codes.Read.FreeTextUnsupported, FreeTextUnsupportedMessage);
            var page = await Data<TEntity, TKey>.Page((Keyset<TEntity>)keyset.Order, keyset.After, keyset.Size, query, context.CancellationToken);
            context.Next = page.Next is { } next ? keyset.Seal(next) : null;
            return new RepositoryQueryResult(page.Items, page.Items.Count, false, page.ReadEvidence);
        }

        private sealed record ContinuedList(
            object Items,
            [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.Never)] string? Next) : IWrappedPayload
        {
            [System.Text.Json.Serialization.JsonIgnore]
            object? IWrappedPayload.Inner => Items;

            object IWrappedPayload.Rewrap(object? transformed)
                => new ContinuedList(transformed ?? Array.Empty<object>(), Next);
        }

        private async Task<RepositoryQueryResult> QueryCollection(QueryDefinition query, string? q, bool allowRawQuery,
            int absoluteMaxRecords, CancellationToken cancellationToken)
        {
            using var partition = EntityContext.With(partition: query.Partition);
            if (!string.IsNullOrWhiteSpace(q))
            {
                if (!allowRawQuery)
                {
                    _logger?.LogInformation(
                        "EntityEndpointService<{Entity}> refused q: this endpoint does not run request text as a provider query.",
                        typeof(TEntity).Name);
                    throw new FreeTextRefusedException(KoanWebConstants.Codes.Read.FreeTextUnsupported, FreeTextUnsupportedMessage);
                }
                if (query.Filter is not null)
                    throw new FreeTextRefusedException(KoanWebConstants.Codes.Read.FreeTextNotComposable, FreeTextNotComposableMessage);

                var repository = Data<TEntity, TKey>.As<IRawQueryRepository<TEntity, TKey>>()
                    ?? throw new NotSupportedException(
                        $"The adapter backing {typeof(TEntity).Name} does not support raw provider queries. " +
                        "Use a LINQ predicate or the JSON filter DSL instead.");
                var raw = await repository.QueryRaw(q, null, query, cancellationToken);
                long total = raw.Items.Count;
                if (raw.WindowApplied && query.CountStrategy is not null)
                    total = (await repository.CountRaw(q, null, cancellationToken)).Value;
                // The provider's own text query is the one read Koan cannot window; the window the provider did not take is
                // taken here, where the raw branch is, and nowhere else.
                var items = raw.Items;
                // The absolute cap holds here as on the governed path: what the provider returned is what was materialized.
                if (absoluteMaxRecords > 0 && items.Count > absoluteMaxRecords)
                    return new RepositoryQueryResult([], Math.Max(total, items.Count), true);
                if (!raw.WindowApplied && query.HasPagination)
                    items = items.Skip(Math.Max(query.EffectivePage() - 1, 0) * query.EffectivePageSize()).Take(query.EffectivePageSize()).ToList();
                return new RepositoryQueryResult(items, total, false);
            }

            int? safetyLimit = absoluteMaxRecords > 0 ? absoluteMaxRecords : null;
            var result = query.CountStrategy is null
                ? await Data<TEntity, TKey>.QueryWithoutCount(query, cancellationToken, safetyLimit)
                : await Data<TEntity, TKey>.QueryWithCount(query, cancellationToken, safetyLimit);
            return new RepositoryQueryResult(result.Items, result.TotalCount,
                result.ExceededSafetyLimit, result.ReadEvidence);
        }

        private static QueryDefinition BuildQueryDefinition(EntityCollectionRequest request, QueryOptions options)
        {
            var query = QueryDefinition.All
                .ForPartition(request.Set)
                .WithSort(options.Sort.ToArray())
                .WithCountStrategy(request.IncludeTotalCount ? CountStrategy.Optimized : null);
            if (request.ApplyPagination && options.Page > 0 && options.PageSize > 0)
                query = query.WithPagination(options.Page, options.PageSize);
            return query;
        }

        private static async Task<object> EnrichRelationships(IReadOnlyList<TEntity> list, EntityRequestContext context, string? set,
            ICollection<Func<bool>> retainedEvidence)
        {
            using var _ = EntityContext.With(partition: set);
            if (list.Count == 0) return Array.Empty<RelationshipGraph<TEntity>>();
            if (list.Any(item => item is not EntityBase)) return list;
            var roots = list.Select(item => (item, GetTypedId(item))).ToArray();
            var checks = new List<Func<bool>>();
            var targets = context.Options.IncludeRelationships ? null : context.Options.RelationshipTargets;
            var enriched = await GovernedRelationshipExpander.ExpandMany<TEntity, TKey>(roots, context, checks, targets);
            foreach (var check in checks)
                retainedEvidence.Add(() =>
                {
                    using var partition = EntityContext.With(partition: set);
                    return check();
                });
            return enriched;
        }

        private static ObjectResult RelationshipRejectedResult(RelationshipQueryRejectedException exception)
            => new(new
            {
                error = "Relationship expansion rejected",
                reason = exception.ReasonCode,
                relationship = $"{exception.ParentType}->{exception.ChildType}.{exception.ReferenceProperty}",
                provider = exception.Provider,
                correction = exception.Correction,
                limit = exception.Limit
            })
            {
                StatusCode = exception.IsLimitExceeded
                    ? StatusCodes.Status413PayloadTooLarge
                    : StatusCodes.Status422UnprocessableEntity
            };

        private static object ApplyShape(string? shape, IReadOnlyList<TEntity> list)
        {
            if (string.Equals(shape, "map", StringComparison.OrdinalIgnoreCase))
            {
                return list.Select(i => new { key = GetEntityId(i), display = GetDisplay(i) }).ToList();
            }
            if (string.Equals(shape, "dict", StringComparison.OrdinalIgnoreCase))
            {
                return list.ToDictionary(i => GetEntityId(i)!, GetDisplay);
            }
            return list;
        }

        private static object? GetEntityId(TEntity entity)
            => EntityDescriptor.For<TEntity>().GetId(entity);

        private static string GetDisplay(TEntity entity)
        {
            var t = entity.GetType();
            return t.GetProperty("Name")?.GetValue(entity) as string
                   ?? t.GetProperty("Title")?.GetValue(entity) as string
                   ?? t.GetProperty("Label")?.GetValue(entity) as string
                   ?? entity.ToString()
                   ?? "";
        }

        private static string[] BuildLinkHeaders(string basePath, IReadOnlyDictionary<string, string?> query, int page, int size, int totalPages)
        {
            if (string.IsNullOrWhiteSpace(basePath) || size <= 0 || totalPages <= 0)
            {
                return [];
            }

            var links = new List<string>();
            string Build(int targetPage, string rel)
            {
                var dict = new Dictionary<string, string?>(query, StringComparer.OrdinalIgnoreCase)
                {
                    ["page"] = targetPage.ToString(),
                    ["size"] = size.ToString()
                };
                var uri = QueryHelpers.AddQueryString(basePath, dict);
                return $"<{uri}>; rel=\"{rel}\"";
            }

            links.Add(Build(1, "first"));
            links.Add(Build(totalPages, "last"));
            if (page > 1)
            {
                links.Add(Build(page - 1, "prev"));
            }
            if (page < totalPages)
            {
                links.Add(Build(page + 1, "next"));
            }
            return links.ToArray();
        }

        private static void ApplyViewHeader(EntityRequestContext context, string? accept)
        {
            string? view = context.Options.View;
            if (!string.IsNullOrWhiteSpace(view))
            {
                context.Headers["Koan-View"] = view;
            }
            else if (!string.IsNullOrWhiteSpace(accept))
            {
                context.Headers["Koan-View"] = ParseViewFromAccept(accept) ?? "full";
            }
            else
            {
                context.Headers["Koan-View"] = "full";
            }
        }

        private static string? ParseViewFromAccept(string accept)
        {
            try
            {
                var parts = accept.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                foreach (var part in parts)
                {
                    var kv = part.Split('=', 2, StringSplitOptions.TrimEntries);
                    if (kv.Length == 2 && kv[0].Equals("view", StringComparison.OrdinalIgnoreCase))
                    {
                        return kv[1].Trim('"');
                    }
                }
            }
            catch
            {
            }
            return null;
        }

        private static async Task<EntityCollectionResult<TEntity>> CollectionShortCircuit(EntityRequestContext context, HookContext<TEntity> hookContext, bool requiresProof = false)
        {
            CopyHookHeaders(context, hookContext);
            var shortCircuit = hookContext.ShortCircuitPayload;
            if ((requiresProof || Filter.HasCounterpart(context.Options.Filter)) && !IsDenial(shortCircuit))
                return new EntityCollectionResult<TEntity>(context, [], 0, null, ReadEvidenceChanged(context));
            if (requiresProof || Filter.HasCounterpart(context.Options.Filter))
            {
                context.Items.Remove(AccessProjection.ManifestKey);
                context.Headers.Clear();
            }
            if ((requiresProof || Filter.HasCounterpart(context.Options.Filter)) && shortCircuit is ObjectResult { StatusCode: >= 400 } denial)
                shortCircuit = new StatusCodeResult(denial.StatusCode.Value);
            if (await AdmitFieldOutput(context, shortCircuit) is { } fieldOutputDenied)
                shortCircuit = fieldOutputDenied;
            if (shortCircuit is IActionResult action)
            {
                return new EntityCollectionResult<TEntity>(context, [], 0, null, action);
            }
            return new EntityCollectionResult<TEntity>(context, [], 0, shortCircuit, shortCircuit);
        }

        private static async Task<EntityModelResult<TEntity>> ModelShortCircuit(EntityRequestContext context, HookContext<TEntity> hookContext, bool requiresProof = false)
        {
            CopyHookHeaders(context, hookContext);
            var shortCircuit = hookContext.ShortCircuitPayload;
            if ((requiresProof || Filter.HasCounterpart(context.Options.Filter)) && !IsDenial(shortCircuit))
                return new EntityModelResult<TEntity>(context, null, null, ReadEvidenceChanged(context));
            if (requiresProof || Filter.HasCounterpart(context.Options.Filter))
            {
                context.Items.Remove(AccessProjection.ManifestKey);
                context.Headers.Clear();
            }
            if ((requiresProof || Filter.HasCounterpart(context.Options.Filter)) && shortCircuit is ObjectResult { StatusCode: >= 400 } denial)
                shortCircuit = new StatusCodeResult(denial.StatusCode.Value);
            if (await AdmitFieldOutput(context, shortCircuit) is { } fieldOutputDenied)
                shortCircuit = fieldOutputDenied;
            if (shortCircuit is IActionResult action)
            {
                return new EntityModelResult<TEntity>(context, default, null, action);
            }
            return new EntityModelResult<TEntity>(context, default, shortCircuit, shortCircuit);
        }

        private static bool IsDenial(object? result)
            => result is StatusCodeResult { StatusCode: >= 400 }
                or ObjectResult { StatusCode: >= 400 } or ForbidResult or ChallengeResult;
}
