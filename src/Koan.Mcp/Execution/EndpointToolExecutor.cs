using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Koan.Core.Json;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core;
using Koan.Data.Core.Commands;
using Koan.Data.Core.Lifecycle;
using Koan.Data.Core.Model;
using Koan.Mcp.CustomTools;
using Koan.Web.Authorization;
using Koan.Web.Controllers;
using Koan.Web.Endpoints;
using Koan.Web.Hooks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Koan.Mcp.Execution;

public sealed class EndpointToolExecutor
{
    private static readonly MethodInfo ExecuteSemanticSearchCoreMethod = typeof(EndpointToolExecutor)
        .GetMethod(nameof(ExecuteSemanticSearchCore), BindingFlags.Static | BindingFlags.NonPublic)!;

    private static readonly MethodInfo ExecuteSearchCoreMethod = typeof(EndpointToolExecutor)
        .GetMethod(nameof(ExecuteSearchCore), BindingFlags.Static | BindingFlags.NonPublic)!;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly McpEntityRegistry _registry;
    private readonly RequestTranslator _requestTranslator;
    private readonly ResponseTranslator _responseTranslator;
    private readonly ILogger<EndpointToolExecutor> _logger;

    public EndpointToolExecutor(
        IServiceScopeFactory scopeFactory,
        McpEntityRegistry registry,
        RequestTranslator requestTranslator,
        ResponseTranslator responseTranslator,
        ILogger<EndpointToolExecutor> logger)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _requestTranslator = requestTranslator ?? throw new ArgumentNullException(nameof(requestTranslator));
        _responseTranslator = responseTranslator ?? throw new ArgumentNullException(nameof(responseTranslator));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    // SEC-0004 Phase 3.3: the caller's principal threads through to EntityRequestContext.User so the data-layer
    // gate / constrain / projection see the real MCP caller. Default null = anonymous (the STDIO default, and the
    // safe fallback for any caller that does not supply one).
    public async Task<McpToolExecutionResult> Execute(string toolName, JsonObject? arguments, CancellationToken cancellationToken, ClaimsPrincipal? user = null)
    {
        if (!_registry.TryGetTool(toolName, out var registration, out var tool))
        {
            return McpToolExecutionResult.Failure(McpErrorCodes.ToolNotFound, $"Tool '{toolName}' is not registered.");
        }

        // WEB-0087: a controller's tools serve the partitions its routes serve, and refuse any other as its routes do.
        if (Koan.Web.Attributes.PartitionsAttribute.Refusal(registration.Realization, RequestTranslator.Partition(arguments)) is { } unserved)
            return _responseTranslator.Refused(tool, Answers.Refused(user, unserved));

        using var scope = _scopeFactory.CreateScope();
        var provider = scope.ServiceProvider;

        // Enforce controller/action [Access] / [RequireScope] gates (RouteAccess.Judged) before binding or invoking.
        if (tool.ControllerAction is { } controllerAction && ControllerSurface.IsControllerGateJudged(controllerAction, registration.Realization))
        {
            var authorize = provider.GetService<IAuthorize>();
            var caller = EntityRequestContextBuilder.NonHttpPrincipal(user);
            var decision = await EntityAuthorization.Decision(
                authorize,
                caller,
                McpEntityGate.ActionFor(tool.Operation),
                controllerAction,
                ct: cancellationToken).ConfigureAwait(false);
            if (decision is not AuthorizeDecision.Allow)
            {
                var context = provider.GetRequiredService<EntityRequestContextBuilder>()
                    .Build(new QueryOptions(), cancellationToken, httpContext: null, user: user);
                return await _responseTranslator.Translate(registration, tool, new EntityEndpointResult(context, null, decision)).ConfigureAwait(false);
            }
        }

        if (tool.DomainMethod is { } domainMethod)
        {
            return await ExecuteDomainVerb(provider, registration, tool, domainMethod, arguments, cancellationToken, user).ConfigureAwait(false);
        }

        if (tool.IsSemanticSearch)
        {
            return await ExecuteSemanticSearch(provider, registration, tool, arguments, cancellationToken, user).ConfigureAwait(false);
        }

        if (tool.IsSearch)
        {
            return await ExecuteSearch(provider, registration, tool, arguments, cancellationToken, user).ConfigureAwait(false);
        }

        // DATA-0183 (RO4): a write tool of a read-only Entity is refused before the payload is validated or bound. A
        // domain verb that writes is refused by the data chokepoint instead.
        if (McpStoragePolicy.Hides(registration, tool))
        {
            return McpToolExecutionResult.Failure(McpErrorCodes.ReadOnly, McpStoragePolicy.Refusal(registration, tool));
        }

        var serviceType = typeof(IEntityEndpointService<>).MakeGenericType(registration.EntityType);
        var service = provider.GetService(serviceType);
        if (service is null)
        {
            _logger.LogError(
                "IEntityEndpointService<{Entity}> is not registered in the current scope.",
                registration.EntityType.Name);
            return McpToolExecutionResult.Failure(
                McpErrorCodes.ServiceUnavailable,
                $"Entity endpoint service for '{registration.DisplayName}' is not available.");
        }

        // AN11 (A3) — project schema-only "did you mean?" corrections BEFORE binding the payload, so an enum
        // typo or a missing required field returns the valid members instead of an opaque bind error. Schema
        // facts only — never row data (walled-means-silent on the error channel).
        if (tool.IsMutation)
        {
            var issues = Schema.SchemaValidator.Validate(tool.InputSchema, arguments);
            if (issues.Count > 0)
            {
                var diag = new JsonObject
                {
                    ["tool"] = toolName,
                    ["reason"] = "validation",
                    ["didYouMean"] = issues
                };
                return McpToolExecutionResult.Failure(
                    McpErrorCodes.InvalidPayload,
                    "Validation failed — see didYouMean for schema-derived corrections.",
                    diag);
            }
        }

        try
        {
            var translation = await _requestTranslator.Translate(provider, registration, tool, arguments, cancellationToken, user);
            var endpointResult = await InvokeService(service, translation);
            return await _responseTranslator.Translate(registration, tool, endpointResult);
        }
        catch (McpRefusalException ex)
        {
            return _responseTranslator.Refused(tool, Answers.Refused(user, ex.Reason));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or NotSupportedException
            or FilterParseException or InvalidFilterFieldException)
        {
            return McpToolExecutionResult.Failure(McpErrorCodes.InvalidPayload, ex.Message);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Invalid JSON payload for tool {Tool}.", toolName);
            var diagnostics = new JsonObject
            {
                ["tool"] = toolName,
                ["reason"] = "invalid_payload"
            };
            return McpToolExecutionResult.Failure(McpErrorCodes.InvalidPayload, ex.Message, diagnostics);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled error while executing MCP tool {Tool}.", toolName);
            var diagnostics = new JsonObject
            {
                ["tool"] = toolName,
                ["reason"] = "execution_error"
            };
            return McpToolExecutionResult.Failure(McpErrorCodes.ExecutionError, ex.Message, diagnostics);
        }
    }

    private async Task<McpToolExecutionResult> ExecuteSemanticSearch(
        IServiceProvider provider,
        McpEntityRegistration registration,
        McpToolDefinition tool,
        JsonObject? arguments,
        CancellationToken cancellationToken,
        ClaimsPrincipal? user)
    {
        var semanticSearch = provider.GetService<IEntitySemanticSearchProvider>();
        if (semanticSearch is null || !semanticSearch.CanSearch(registration.EntityType))
        {
            return McpToolExecutionResult.Failure(
                McpErrorCodes.ServiceUnavailable,
                $"Semantic search is not available for '{registration.DisplayName}'.");
        }

        var builder = provider.GetRequiredService<EntityRequestContextBuilder>();
        var context = builder.Build(new QueryOptions(), cancellationToken, httpContext: null, user: user);

        var authorize = provider.GetService<IAuthorize>();
        var denied = await EntityAuthorization.Decide(authorize, context.User, EntityAuthorizeActions.Read, registration.EntityType, cancellationToken)
            .ConfigureAwait(false);
        if (denied is not null)
        {
            return await _responseTranslator.Translate(registration, tool, new EntityEndpointResult(context, null, denied)).ConfigureAwait(false);
        }

        var args = arguments ?? new JsonObject();
        var query = McpJson.AsString(McpJson.TryGet(args, "query"));
        if (string.IsNullOrWhiteSpace(query))
        {
            return McpToolExecutionResult.Failure(McpErrorCodes.InvalidPayload, "Missing required 'query' parameter.");
        }

        var topK = 10;
        if (McpJson.TryGet(args, "topK") is { } topKNode && topKNode.GetValueKind() != JsonValueKind.Null)
        {
            if (!McpJson.TryGetInt32(topKNode, out topK))
                return McpToolExecutionResult.Failure(McpErrorCodes.InvalidPayload, "Parameter 'topK' must be an integer.");
        }
        topK = Math.Clamp(topK, 1, 100);

        double? minScore = null;
        if (McpJson.TryGet(args, "minScore") is { } minScoreNode && minScoreNode.GetValueKind() != JsonValueKind.Null)
        {
            if (minScoreNode is not JsonValue jv || !TryReadDouble(jv, out var parsedScore) || !double.IsFinite(parsedScore))
                return McpToolExecutionResult.Failure(McpErrorCodes.InvalidPayload, "Parameter 'minScore' must be a finite number.");
            minScore = parsedScore;
        }

        try
        {
            var searchTask = (Task<object>)ExecuteSemanticSearchCoreMethod
                .MakeGenericMethod(registration.EntityType)
                .Invoke(null, [provider, context, semanticSearch, query, topK, minScore, cancellationToken])!;
            var visibleHits = await searchTask.ConfigureAwait(false);

            var payload = await McpJson.FromApplicationObject(visibleHits, context.Services, context.User, cancellationToken).ConfigureAwait(false);
            var headers = context.Headers.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
            var warnings = context.Warnings.ToArray();
            var diagnostics = new JsonObject
            {
                ["entity"] = registration.DisplayName,
                ["operation"] = "SemanticSearch",
                ["shortCircuited"] = false
            };

            return McpToolExecutionResult.SuccessResult(payload, null, headers, warnings, diagnostics);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or NotSupportedException)
        {
            return McpToolExecutionResult.Failure(McpErrorCodes.InvalidPayload, ex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Semantic search tool {Tool} failed.", tool.Name);
            return McpToolExecutionResult.Failure(McpErrorCodes.ExecutionError, ex.Message);
        }
    }

    private static async Task<object> ExecuteSemanticSearchCore<TEntity>(
        IServiceProvider provider,
        EntityRequestContext context,
        IEntitySemanticSearchProvider semanticSearch,
        string query,
        int topK,
        double? minScore,
        CancellationToken ct)
        where TEntity : class, IEntity
    {
        var pipeline = provider.GetService<IEntityHookPipeline<TEntity>>();
        if (pipeline is not null)
        {
            var hookContext = pipeline.CreateContext(context);
            if (!await pipeline.BuildOptions(hookContext, context.Options).ConfigureAwait(false))
            {
                return new List<SemanticSearchHitDto<TEntity>>();
            }
        }

        if (context.Options.Filter is null)
        {
            var accessor = provider.GetService<EntityAccess<TEntity>>();
            if (accessor is not null)
            {
                accessor.Bind(context);
                var accessFilter = new AccessFilter<TEntity>();
                accessor.Constrain(accessFilter, AccessAction.Read);
                context.Options.Filter = accessFilter.Filter;
            }
        }

        var rowConstraint = Filter.Snapshot(context.Options.Filter);
        var hits = await semanticSearch.Search(
            typeof(TEntity),
            query,
            topK,
            minScore,
            rowConstraint,
            ct).ConfigureAwait(false);

        Func<TEntity, bool>? rowFilter = rowConstraint is not null && !Filter.HasCounterpart(rowConstraint)
            ? InMemoryFilterEvaluator.Compile<TEntity>(rowConstraint)
            : null;

        var visible = new List<SemanticSearchHitDto<TEntity>>(hits.Count);
        foreach (var hit in hits)
        {
            if (hit.Entity is not TEntity entity) continue;
            if (rowFilter is not null && !rowFilter(entity)) continue;
            visible.Add(new SemanticSearchHitDto<TEntity>(entity, hit.Score));
        }

        return visible;
    }

    private sealed record SemanticSearchHitDto<TEntity>(TEntity Item, double Score);

    private async Task<McpToolExecutionResult> ExecuteSearch(
        IServiceProvider provider,
        McpEntityRegistration registration,
        McpToolDefinition tool,
        JsonObject? arguments,
        CancellationToken cancellationToken,
        ClaimsPrincipal? user)
    {
        var searchProvider = provider.GetService<IEntitySearchProvider>();
        if (searchProvider is null
            || !Koan.Data.Core.Model.EntityDescriptor.TryFor(registration.EntityType, out var searchDescriptor)
            || searchDescriptor.Search is null
            || !searchProvider.CanSearch(registration.EntityType))
        {
            return McpToolExecutionResult.Failure(
                McpErrorCodes.ServiceUnavailable,
                $"Search is not available for '{registration.DisplayName}'.");
        }

        var builder = provider.GetRequiredService<EntityRequestContextBuilder>();
        var context = builder.Build(new QueryOptions(), cancellationToken, httpContext: null, user: user);

        var authorize = provider.GetService<IAuthorize>();
        var denied = await EntityAuthorization.Decide(authorize, context.User, EntityAuthorizeActions.Read, registration.EntityType, cancellationToken)
            .ConfigureAwait(false);
        if (denied is not null)
        {
            return await _responseTranslator.Translate(registration, tool, new EntityEndpointResult(context, null, denied)).ConfigureAwait(false);
        }

        var args = arguments ?? new JsonObject();
        var query = McpJson.AsString(McpJson.TryGet(args, "query"));
        if (string.IsNullOrWhiteSpace(query))
        {
            return McpToolExecutionResult.Failure(McpErrorCodes.InvalidPayload, "Missing required 'query' parameter.");
        }

        var topK = 10;
        if (McpJson.TryGet(args, "topK") is { } topKNode && topKNode.GetValueKind() != JsonValueKind.Null)
        {
            if (!McpJson.TryGetInt32(topKNode, out topK))
                return McpToolExecutionResult.Failure(McpErrorCodes.InvalidPayload, "Parameter 'topK' must be an integer.");
        }
        topK = Math.Clamp(topK, 1, 100);

        double? minScore = null;
        if (McpJson.TryGet(args, "minScore") is { } minScoreNode && minScoreNode.GetValueKind() != JsonValueKind.Null)
        {
            if (minScoreNode is not JsonValue jv || !TryReadDouble(jv, out var parsedScore) || !double.IsFinite(parsedScore))
                return McpToolExecutionResult.Failure(McpErrorCodes.InvalidPayload, "Parameter 'minScore' must be a finite number.");
            minScore = parsedScore;
        }

        var partition = RequestTranslator.Partition(args);

        try
        {
            var searchTask = (Task<object>)ExecuteSearchCoreMethod
                .MakeGenericMethod(registration.EntityType)
                .Invoke(null, [provider, context, searchProvider, query, topK, minScore, partition, cancellationToken])!;
            var visibleHits = await searchTask.ConfigureAwait(false);

            var payload = await McpJson.FromApplicationObject(visibleHits, context.Services, context.User, cancellationToken).ConfigureAwait(false);
            var headers = context.Headers.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
            var warnings = context.Warnings.ToArray();
            var diagnostics = new JsonObject
            {
                ["entity"] = registration.DisplayName,
                ["operation"] = "Search",
                ["shortCircuited"] = false
            };

            return McpToolExecutionResult.SuccessResult(payload, null, headers, warnings, diagnostics);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or NotSupportedException)
        {
            return McpToolExecutionResult.Failure(McpErrorCodes.InvalidPayload, ex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Search tool {Tool} failed.", tool.Name);
            return McpToolExecutionResult.Failure(McpErrorCodes.ExecutionError, ex.Message);
        }
    }

    private static async Task<object> ExecuteSearchCore<TEntity>(
        IServiceProvider provider,
        EntityRequestContext context,
        IEntitySearchProvider searchProvider,
        string query,
        int topK,
        double? minScore,
        string? partition,
        CancellationToken ct)
        where TEntity : class, IEntity
    {
        using var partitionScope = string.IsNullOrWhiteSpace(partition)
            ? null
            : EntityContext.With(partition: partition);

        var pipeline = provider.GetService<IEntityHookPipeline<TEntity>>();
        if (pipeline is not null)
        {
            var hookContext = pipeline.CreateContext(context);
            if (!await pipeline.BuildOptions(hookContext, context.Options).ConfigureAwait(false))
            {
                return new List<SearchHitDto<TEntity>>();
            }
        }

        if (context.Options.Filter is null)
        {
            var accessor = provider.GetService<EntityAccess<TEntity>>();
            if (accessor is not null)
            {
                accessor.Bind(context);
                var accessFilter = new AccessFilter<TEntity>();
                accessor.Constrain(accessFilter, AccessAction.Read);
                context.Options.Filter = accessFilter.Filter;
            }
        }

        var rowConstraint = Filter.Snapshot(context.Options.Filter);
        var hits = await searchProvider.Search(
            typeof(TEntity),
            query,
            topK,
            minScore,
            filter: rowConstraint,
            partition: partition,
            ct: ct).ConfigureAwait(false);

        Func<TEntity, bool>? rowFilter = rowConstraint is not null && !Filter.HasCounterpart(rowConstraint)
            ? InMemoryFilterEvaluator.Compile<TEntity>(rowConstraint)
            : null;

        var visible = new List<SearchHitDto<TEntity>>(hits.Count);
        foreach (var hit in hits)
        {
            if (hit.Entity is not TEntity entity) continue;
            if (rowFilter is not null && !rowFilter(entity)) continue;
            visible.Add(new SearchHitDto<TEntity>(entity, hit.Score, hit.Snippet));
        }

        return visible;
    }

    private sealed record SearchHitDto<TEntity>(
        TEntity Item,
        double Score,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Snippet = null);

    private static bool TryReadDouble(JsonValue jv, out double value)
    {
        switch (jv.GetValueKind())
        {
            case JsonValueKind.Number:
                return jv.TryGetValue(out value);
            case JsonValueKind.String:
                if (jv.TryGetValue<string>(out var s) && double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value))
                    return true;
                value = 0;
                return false;
            default:
                value = 0;
                return false;
        }
    }

    private static async Task<EntityEndpointResult> InvokeService(object service, RequestTranslation translation)
    {
        if (service is null) throw new ArgumentNullException(nameof(service));
        if (translation is null) throw new ArgumentNullException(nameof(translation));

        var method = service.GetType().GetMethod(translation.MethodName);
        if (method is null)
        {
            throw new InvalidOperationException($"Service '{service.GetType().FullName}' does not implement {translation.MethodName}.");
        }

        if (method.Invoke(service, new[] { translation.Request }) is not Task task)
        {
            throw new InvalidOperationException($"Invocation of {translation.MethodName} did not return a Task instance.");
        }

        await task;
        var resultProperty = task.GetType().GetProperty("Result");
        if (resultProperty?.GetValue(task) is not EntityEndpointResult result)
        {
            throw new InvalidOperationException($"Invocation of {translation.MethodName} did not yield an EntityEndpointResult.");
        }

        return result;
    }

    private async Task<McpToolExecutionResult> ExecuteDomainVerb(
        IServiceProvider provider,
        McpEntityRegistration registration,
        McpToolDefinition tool,
        MethodInfo domainMethod,
        JsonObject? arguments,
        CancellationToken cancellationToken,
        ClaimsPrincipal? user)
    {
        var caller = EntityRequestContextBuilder.NonHttpPrincipal(user);
        var action = McpEntityGate.ActionFor(tool);

        if (domainMethod.GetCustomAttribute<AccessAttribute>(inherit: true) is { } methodAccess)
        {
            var actionGate = AccessGateParser.Parse(
                domainMethod.Name,
                methodAccess.Read,
                methodAccess.Write,
                methodAccess.Remove,
                methodAccess.All).For(action);
            var decision = AccessGateEvaluator.Evaluate(actionGate, caller, ownerSatisfied: caller.Identity?.IsAuthenticated == true);
            if (decision is not AuthorizeDecision.Allow)
            {
                return DomainVerbAccessDenied(registration, tool, domainMethod, decision, caller);
            }
        }
        else
        {
            var authorize = provider.GetService<IAuthorize>();
            AuthorizeDecision? denied;
            if (authorize is not null)
            {
                denied = await EntityAuthorization.Decide(authorize, caller, action, registration.EntityType, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                var gateCache = provider.GetService<IAccessGateCache>();
                var gate = gateCache?.GetOrCompile(registration.EntityType) ?? AccessGateCache.Compile(registration.EntityType);
                var decision = AccessGateEvaluator.Evaluate(gate.For(action), caller, ownerSatisfied: caller.Identity?.IsAuthenticated == true);
                denied = decision is AuthorizeDecision.Allow ? null : decision;
            }

            if (denied is not null)
            {
                return DomainVerbAccessDenied(registration, tool, domainMethod, denied, caller);
            }
        }

        var args = arguments ?? new JsonObject();
        var idNode = McpJson.TryGet(args, "id");
        if (idNode is null || idNode.GetValueKind() == JsonValueKind.Null)
        {
            return DomainVerbProblem(
                registration,
                domainMethod,
                tool,
                McpErrorCodes.InvalidPayload,
                new Problem(
                    StatusCodes.Status400BadRequest,
                    "Missing required 'id' parameter.",
                    Errors: new Dictionary<string, string[]> { ["id"] = ["'id' is required."] }));
        }

        object typedKey;
        try
        {
            var rawKey = ConvertDomainVerbKey(idNode, registration.KeyType);
            typedKey = EntityDescriptor.For(registration.EntityType).CoerceKey(rawKey);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidCastException or ArgumentException)
        {
            return DomainVerbProblem(
                registration,
                domainMethod,
                tool,
                McpErrorCodes.InvalidPayload,
                new Problem(
                    StatusCodes.Status400BadRequest,
                    ex.Message,
                    Errors: new Dictionary<string, string[]> { ["id"] = [ex.Message] }));
        }

        // ARCH-0150: the Entity's generated operations supply (TEntity, TKey) statically, so a value-type key
        // (Entity<Guid>, Entity<long>) has native code under NativeAOT; no MakeGenericMethod over the key.
        var visitor = new DomainVerbDispatch(this, provider, registration, tool, domainMethod, typedKey, args, caller, cancellationToken);
        return await EntityOperations.For(registration.EntityType).Accept(visitor).ConfigureAwait(false);
    }

    private sealed class DomainVerbDispatch(
        EndpointToolExecutor owner,
        IServiceProvider provider,
        McpEntityRegistration registration,
        McpToolDefinition tool,
        MethodInfo domainMethod,
        object typedKey,
        JsonObject args,
        ClaimsPrincipal caller,
        CancellationToken cancellationToken) : IEntityKeyVisitor<Task<McpToolExecutionResult>>
    {
        public Task<McpToolExecutionResult> Visit<TEntity, TKey>()
            where TEntity : class, IEntity<TKey>
            where TKey : notnull
            => owner.ExecuteDomainVerbTyped<TEntity, TKey>(
                provider,
                registration,
                tool,
                domainMethod,
                (TKey)typedKey,
                args,
                caller,
                cancellationToken);
    }

    private async Task<McpToolExecutionResult> ExecuteDomainVerbTyped<TEntity, TKey>(
        IServiceProvider provider,
        McpEntityRegistration registration,
        McpToolDefinition tool,
        MethodInfo domainMethod,
        TKey key,
        JsonObject args,
        ClaimsPrincipal caller,
        CancellationToken cancellationToken)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        var partition = RequestTranslator.Partition(args);
        using var partitionScope = string.IsNullOrWhiteSpace(partition) ? null : EntityContext.With(partition: partition);

        var contextBuilder = provider.GetRequiredService<EntityRequestContextBuilder>();
        var requestContext = contextBuilder.Build(new QueryOptions(), cancellationToken, httpContext: null, user: caller);

        var pipeline = provider.GetService<IEntityHookPipeline<TEntity>>();
        var accessor = provider.GetService<EntityAccess<TEntity>>();
        if (pipeline is not null)
        {
            var hookContext = pipeline.CreateContext(requestContext);
            if (!await pipeline.BuildOptions(hookContext, requestContext.Options).ConfigureAwait(false))
            {
                return DomainVerbHookShortCircuit(registration, tool, domainMethod, hookContext);
            }
        }
        else if (accessor is not null)
        {
            accessor.Bind(requestContext);
            var accessFilter = new AccessFilter<TEntity>();
            accessor.Constrain(accessFilter, AccessAction.Read);
            requestContext.Options.Filter = Filter.And(requestContext.Options.Filter, accessFilter.Filter);
        }

        var readFilter = Filter.Snapshot(requestContext.Options.Filter);
        TEntity? entity;
        try
        {
            if (Filter.HasCounterpart(readFilter))
            {
                var dataService = provider.GetRequiredService<IDataService>();
                if (dataService.GetRepository<TEntity, TKey>() is not IQueryRepository<TEntity, TKey> queryRepository)
                {
                    return DomainVerbProblem(
                        registration,
                        domainMethod,
                        tool,
                        McpErrorCodes.InvalidPayload,
                        new Problem(StatusCodes.Status400BadRequest, "The selected connector does not support governed structured reads."));
                }

                var query = QueryDefinition.All.ForPartition(partition).WithPagination(1, 1)
                    .Where(Filter.And(Filter.Eq(nameof(IEntity<TKey>.Id), key), readFilter));
                var result = await queryRepository.Query(query.WithCountStrategy(null), cancellationToken).ConfigureAwait(false);
                entity = result.Items.SingleOrDefault();
            }
            else
            {
                entity = await Data<TEntity, TKey>.Get(key, cancellationToken).ConfigureAwait(false);
                if (entity is not null && readFilter is not null)
                {
                    Filter.RequireRowOnly(readFilter, "Domain verb row visibility evaluation");
                    if (!InMemoryFilterEvaluator.Compile<TEntity>(readFilter)(entity))
                    {
                        entity = null;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
            return DomainVerbProblem(
                registration,
                domainMethod,
                tool,
                McpErrorCodes.InvalidPayload,
                new Problem(StatusCodes.Status400BadRequest, ex.Message));
        }

        if (entity is null)
        {
            var refused = Answers.Refused(caller, Reason.Absent(Answers.Nothing)) as ObjectResult;
            var problem = refused?.Value as Problem ?? new Problem(StatusCodes.Status404NotFound, Answers.Nothing);
            return DomainVerbProblem(
                registration,
                domainMethod,
                tool,
                McpErrorCodes.NotFound,
                problem);
        }

        var verbAction = McpEntityGate.ActionFor(tool);
        if (!string.Equals(verbAction, EntityAuthorizeActions.Read, StringComparison.OrdinalIgnoreCase) && accessor is not null)
        {
            try
            {
                accessor.Bind(requestContext);
                Filter? mutationFilter;
                if (string.Equals(verbAction, EntityAuthorizeActions.Remove, StringComparison.OrdinalIgnoreCase))
                {
                    var deleteFilter = new AccessFilter<TEntity>();
                    accessor.Constrain(deleteFilter, AccessAction.Delete);
                    if (deleteFilter.Filter is null)
                    {
                        var fallbackRead = new AccessFilter<TEntity>();
                        accessor.Constrain(fallbackRead, AccessAction.Read);
                        mutationFilter = fallbackRead.Filter;
                    }
                    else
                    {
                        mutationFilter = deleteFilter.Filter;
                    }

                    if (mutationFilter is not null)
                    {
                        Filter.RequireRowOnly(mutationFilter, "Delete access constraint");
                    }
                }
                else
                {
                    var updateFilter = new AccessFilter<TEntity>();
                    accessor.Constrain(updateFilter, AccessAction.Update);
                    mutationFilter = updateFilter.Filter;
                    if (mutationFilter is not null)
                    {
                        Filter.RequireRowOnly(mutationFilter, "Update access constraint");
                    }
                }

                if (mutationFilter is not null && !InMemoryFilterEvaluator.Compile<TEntity>(mutationFilter)(entity))
                {
                    var refused = Answers.Refused(caller, Reason.Absent(Answers.Nothing)) as ObjectResult;
                    var problem = refused?.Value as Problem ?? new Problem(StatusCodes.Status404NotFound, Answers.Nothing);
                    return DomainVerbProblem(
                        registration,
                        domainMethod,
                        tool,
                        McpErrorCodes.NotFound,
                        problem);
                }
            }
            catch (NotSupportedException ex)
            {
                return DomainVerbProblem(
                    registration,
                    domainMethod,
                    tool,
                    McpErrorCodes.InvalidPayload,
                    new Problem(StatusCodes.Status400BadRequest, ex.Message));
            }
        }

        if (McpJson.TryGet(args, "expectedVersion") is { } versionNode
            && versionNode.GetValueKind() != JsonValueKind.Null
            && EntityDescriptor.For<TEntity>().Version is { } versionToken)
        {
            if (!TryParseVersionValue(versionNode, versionToken.ClrType, out var expectedVersion))
            {
                return DomainVerbProblem(
                    registration,
                    domainMethod,
                    tool,
                    McpErrorCodes.InvalidPayload,
                    new Problem(
                        StatusCodes.Status400BadRequest,
                        $"Invalid 'expectedVersion' value for {versionToken.ClrType.Name}.",
                        Errors: new Dictionary<string, string[]>
                        {
                            ["expectedVersion"] = [$"'{McpJson.ToCompactJson(versionNode)}' cannot be read as {versionToken.ClrType.Name}."]
                        }));
            }

            var currentVersion = versionToken.Get(entity);
            if (!Equals(currentVersion, expectedVersion))
            {
                return DomainVerbProblem(
                    registration,
                    domainMethod,
                    tool,
                    McpErrorCodes.Rejected,
                    new Problem(
                        StatusCodes.Status412PreconditionFailed,
                        $"Version mismatch: expected '{expectedVersion}', actual '{currentVersion}'.",
                        "concurrency"));
            }
        }

        var parameters = domainMethod.GetParameters();
        var boundArgs = new object?[parameters.Length];
        var nullabilityContext = new NullabilityInfoContext();

        for (var i = 0; i < parameters.Length; i++)
        {
            var param = parameters[i];
            if (param.ParameterType == typeof(CancellationToken))
            {
                boundArgs[i] = cancellationToken;
                continue;
            }

            if (param.IsDefined(typeof(FromServicesAttribute), inherit: true))
            {
                var isOptionalService = param.HasDefaultValue
                    || Nullable.GetUnderlyingType(param.ParameterType) is not null
                    || nullabilityContext.Create(param).ReadState == NullabilityState.Nullable;
                boundArgs[i] = isOptionalService
                    ? provider.GetService(param.ParameterType) ?? (param.HasDefaultValue ? ResolveDefaultValue(param) : null)
                    : provider.GetRequiredService(param.ParameterType);
                continue;
            }

            if (param.ParameterType == typeof(IServiceProvider))
            {
                boundArgs[i] = provider;
                continue;
            }

            if (param.ParameterType == typeof(ClaimsPrincipal))
            {
                boundArgs[i] = caller;
                continue;
            }

            var paramName = param.Name ?? $"arg{i}";
            if (McpJson.TryGetProperty(args, paramName, out _, out var argNode)
                && argNode is not null
                && argNode.GetValueKind() != JsonValueKind.Null)
            {
                try
                {
                    boundArgs[i] = argNode.Deserialize(param.ParameterType, KoanJson.WireOptions);
                }
                catch (Exception ex) when (ex is JsonException or FormatException or InvalidCastException or ArgumentException or NotSupportedException or OverflowException)
                {
                    return DomainVerbProblem(
                        registration,
                        domainMethod,
                        tool,
                        McpErrorCodes.InvalidPayload,
                        new Problem(
                            StatusCodes.Status400BadRequest,
                            $"Invalid value for '{paramName}': {ex.Message}",
                            Errors: new Dictionary<string, string[]>
                            {
                                [paramName] = [$"'{McpJson.ToCompactJson(argNode)}' cannot be read as {param.ParameterType.Name}."]
                            }));
                }
            }
            else if (param.HasDefaultValue)
            {
                boundArgs[i] = ResolveDefaultValue(param);
            }
            else if (Nullable.GetUnderlyingType(param.ParameterType) is not null
                     || nullabilityContext.Create(param).ReadState == NullabilityState.Nullable)
            {
                boundArgs[i] = null;
            }
            else
            {
                return DomainVerbProblem(
                    registration,
                    domainMethod,
                    tool,
                    McpErrorCodes.InvalidPayload,
                    new Problem(
                        StatusCodes.Status400BadRequest,
                        $"Missing required parameter '{paramName}'.",
                        Errors: new Dictionary<string, string[]> { [paramName] = [$"'{paramName}' is required."] }));
            }
        }

        object? invokedResult;
        try
        {
            try
            {
                invokedResult = domainMethod.Invoke(entity, boundArgs);
            }
            catch (TargetInvocationException tie) when (tie.InnerException is not null)
            {
                ExceptionDispatchInfo.Throw(tie.InnerException);
                throw; // unreachable
            }

            switch (invokedResult)
            {
                case Task task:
                    await task.ConfigureAwait(false);
                    invokedResult = GetTaskResult(task);
                    break;
                case ValueTask valueTask:
                    await valueTask.ConfigureAwait(false);
                    invokedResult = null;
                    break;
                case { } genericValueTask when genericValueTask.GetType().IsGenericType
                    && genericValueTask.GetType().GetGenericTypeDefinition() == typeof(ValueTask<>):
                    var asTask = (Task)genericValueTask.GetType().GetMethod(nameof(ValueTask<int>.AsTask))!.Invoke(genericValueTask, null)!;
                    await asTask.ConfigureAwait(false);
                    invokedResult = GetTaskResult(asTask);
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Refusal refusal)
        {
            var problem = Answers.Refused(caller, refusal.Reason) is ObjectResult { Value: Problem p }
                ? p
                : new Problem(StatusCodes.Status400BadRequest, refusal.Reason.Text, refusal.Reason.Word);
            var code = problem.Status switch
            {
                StatusCodes.Status401Unauthorized => McpErrorCodes.Unauthenticated,
                StatusCodes.Status403Forbidden => McpErrorCodes.Forbidden,
                StatusCodes.Status404NotFound => McpErrorCodes.NotFound,
                _ => McpErrorCodes.Rejected,
            };
            return DomainVerbProblem(registration, domainMethod, tool, code, problem);
        }
        catch (EntityLifecycleCancelledException cancelled)
        {
            var reason = string.IsNullOrWhiteSpace(cancelled.ReasonCode)
                ? Reason.Conflict(cancelled.Message)
                : Reason.Conflict(cancelled.ReasonCode, cancelled.Message);
            var problem = Answers.Refused(caller, reason) is ObjectResult { Value: Problem p }
                ? p
                : new Problem(StatusCodes.Status409Conflict, cancelled.Message, "conflict");
            return DomainVerbProblem(registration, domainMethod, tool, McpErrorCodes.Rejected, problem);
        }
        catch (UniqueValueConflictException conflict)
        {
            var problem = new Problem(
                StatusCodes.Status409Conflict,
                conflict.Message,
                DataFailure.ProblemWord(conflict.Failure.Kind, conflict.Failure.DataKind));
            return DomainVerbProblem(registration, domainMethod, tool, McpErrorCodes.Rejected, problem);
        }
        catch (ValidationException validation)
        {
            return DomainVerbProblem(
                registration,
                domainMethod,
                tool,
                McpErrorCodes.Rejected,
                new Problem(StatusCodes.Status422UnprocessableEntity, validation.Message, "invalid"));
        }
        catch (StorageReadOnlyException readOnly)
        {
            // DATA-0183: the data chokepoint refused the verb's write before any row changed; its text is the correction.
            return McpToolExecutionResult.Failure(
                McpErrorCodes.ReadOnly,
                readOnly.Message,
                new JsonObject
                {
                    ["entity"] = registration.DisplayName,
                    ["operation"] = domainMethod.Name,
                    ["tool"] = tool.Name,
                    ["reason"] = readOnly.Code
                });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Domain verb '{Tool}' on {Entity} failed.", tool.Name, registration.DisplayName);
            return McpToolExecutionResult.Failure(
                McpErrorCodes.ExecutionError,
                ex.Message,
                new JsonObject
                {
                    ["entity"] = registration.DisplayName,
                    ["operation"] = domainMethod.Name,
                    ["tool"] = tool.Name,
                    ["reason"] = "execution_error"
                });
        }

        var returnsVoid = domainMethod.ReturnType == typeof(void)
            || domainMethod.ReturnType == typeof(Task)
            || domainMethod.ReturnType == typeof(ValueTask);
        var valueToSerialize = returnsVoid ? entity : invokedResult;
        var payload = await McpJson.FromApplicationObject(valueToSerialize, provider, caller, cancellationToken).ConfigureAwait(false);
        var diagnostics = new JsonObject
        {
            ["entity"] = registration.DisplayName,
            ["operation"] = domainMethod.Name,
            ["shortCircuited"] = false
        };

        return McpToolExecutionResult.SuccessResult(
            payload,
            shortCircuit: null,
            new Dictionary<string, string>(),
            [],
            diagnostics);
    }

    private static McpToolExecutionResult DomainVerbHookShortCircuit<TEntity>(
        McpEntityRegistration registration,
        McpToolDefinition tool,
        MethodInfo domainMethod,
        HookContext<TEntity> hookContext)
    {
        if (hookContext.ShortCircuitResult is ObjectResult { Value: Problem problem } && problem.Status >= StatusCodes.Status400BadRequest)
        {
            return DomainVerbProblem(registration, domainMethod, tool, ErrorCodeForStatus(problem.Status), problem);
        }

        var status = hookContext.ShortCircuitResult switch
        {
            ChallengeResult => StatusCodes.Status401Unauthorized,
            ForbidResult => StatusCodes.Status403Forbidden,
            NotFoundResult or NotFoundObjectResult => StatusCodes.Status404NotFound,
            StatusCodeResult sc when sc.StatusCode >= StatusCodes.Status400BadRequest => sc.StatusCode,
            ObjectResult { StatusCode: >= StatusCodes.Status400BadRequest and var s } => s,
            _ => StatusCodes.Status403Forbidden,
        };

        var fallbackProblem = status switch
        {
            StatusCodes.Status401Unauthorized => new Problem(StatusCodes.Status401Unauthorized, "Sign in to do this."),
            StatusCodes.Status404NotFound => new Problem(StatusCodes.Status404NotFound, Answers.Nothing),
            _ => new Problem(status, "This isn't open to you.")
        };

        return DomainVerbProblem(registration, domainMethod, tool, ErrorCodeForStatus(status), fallbackProblem);
    }

    private McpToolExecutionResult DomainVerbAccessDenied(
        McpEntityRegistration registration,
        McpToolDefinition tool,
        MethodInfo domainMethod,
        AuthorizeDecision decision,
        ClaimsPrincipal caller)
    {
        if (decision is AuthorizeDecision.Refuse refuse)
        {
            var refusedProblem = Answers.Refused(caller, refuse.Reason) is ObjectResult { Value: Problem p }
                ? p
                : new Problem(StatusCodes.Status403Forbidden, refuse.Reason.Text, refuse.Reason.Word);
            return DomainVerbProblem(registration, domainMethod, tool, ErrorCodeForStatus(refusedProblem.Status), refusedProblem);
        }

        if (decision is AuthorizeDecision.Absent)
        {
            return DomainVerbProblem(
                registration,
                domainMethod,
                tool,
                McpErrorCodes.NotFound,
                new Problem(StatusCodes.Status404NotFound, Answers.Nothing));
        }

        var challenged = decision is AuthorizeDecision.Challenge;
        var status = challenged ? StatusCodes.Status401Unauthorized : StatusCodes.Status403Forbidden;
        var message = challenged
            ? $"Authentication is required to call '{tool.Name}'."
            : $"The caller may not call '{tool.Name}'.";
        return DomainVerbProblem(
            registration,
            domainMethod,
            tool,
            challenged ? McpErrorCodes.Unauthenticated : McpErrorCodes.Forbidden,
            new Problem(status, message));
    }

    private static McpToolExecutionResult DomainVerbProblem(
        McpEntityRegistration registration,
        MethodInfo domainMethod,
        McpToolDefinition tool,
        string errorCode,
        Problem problem)
    {
        var problemJson = ToolAnswers.Json(problem);
        var message = $"'{tool.Name}' was refused ({problem.Status}): {ToolAnswers.Say(problem.Status, problemJson) ?? problem.Detail ?? problem.Title}";
        var diagnostics = new JsonObject
        {
            ["entity"] = registration.DisplayName,
            ["operation"] = domainMethod.Name,
            ["shortCircuited"] = true,
            ["shortCircuitStatusCode"] = problem.Status
        };
        return McpToolExecutionResult.Refused(
            errorCode,
            message,
            problemJson.DeepClone(),
            new Dictionary<string, string>(),
            [],
            diagnostics,
            problemJson);
    }

    private static string ErrorCodeForStatus(int status) => status switch
    {
        StatusCodes.Status401Unauthorized => McpErrorCodes.Unauthenticated,
        StatusCodes.Status403Forbidden => McpErrorCodes.Forbidden,
        StatusCodes.Status404NotFound => McpErrorCodes.NotFound,
        _ => McpErrorCodes.Rejected,
    };

    private static object ConvertDomainVerbKey(JsonNode node, Type keyType)
    {
        if (keyType == typeof(string))
        {
            return McpJson.TryGetStrictString(node, out var str) ? (str ?? "") : McpJson.ToCompactJson(node);
        }

        if (keyType == typeof(Guid))
        {
            var text = McpJson.AsString(node);
            if (string.IsNullOrWhiteSpace(text) || !Guid.TryParse(text, out var guid))
            {
                throw new JsonException($"Invalid Guid value '{text}'.");
            }
            return guid;
        }

        return node.Deserialize(keyType, KoanJson.WireOptions)
            ?? throw new JsonException($"Unable to convert key value to {keyType.Name}.");
    }

    private static bool TryParseVersionValue(JsonNode node, Type versionType, out object? value)
    {
        if (versionType == typeof(long))
        {
            if (node is JsonValue jv)
            {
                if (jv.GetValueKind() == JsonValueKind.Number && jv.TryGetValue<long>(out var l))
                {
                    value = l;
                    return true;
                }
                if (jv.GetValueKind() == JsonValueKind.String
                    && long.TryParse(jv.GetValue<string>(), NumberStyles.Integer, CultureInfo.InvariantCulture, out l))
                {
                    value = l;
                    return true;
                }
            }
            value = null;
            return false;
        }

        if (versionType == typeof(int))
        {
            if (McpJson.TryGetInt32(node, out var i))
            {
                value = i;
                return true;
            }
            value = null;
            return false;
        }

        if (versionType == typeof(string))
        {
            value = McpJson.AsString(node);
            return value is not null;
        }

        value = null;
        return false;
    }

    private static object? ResolveDefaultValue(ParameterInfo param)
    {
        var value = param.DefaultValue;
        if (value is null && param.ParameterType.IsValueType && Nullable.GetUnderlyingType(param.ParameterType) is null)
        {
            return Activator.CreateInstance(param.ParameterType);
        }
        return value;
    }

    private static object? GetTaskResult(Task task)
    {
        var type = task.GetType();
        if (!type.IsGenericType) return null;
        var value = type.GetProperty("Result")?.GetValue(task);
        return value is not null && value.GetType().Name == "VoidTaskResult" ? null : value;
    }
}
