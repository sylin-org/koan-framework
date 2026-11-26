using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Web.Authorization;
using Koan.Web.Controllers;
using Koan.Web.Endpoints;
using Koan.Web.Hooks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Koan.Mcp.Execution;

public sealed class EndpointToolExecutor
{
    private static readonly MethodInfo FilterSemanticHitsMethod = typeof(EndpointToolExecutor)
        .GetMethod(nameof(FilterSemanticHits), BindingFlags.Static | BindingFlags.NonPublic)!;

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

        if (tool.IsSemanticSearch)
        {
            return await ExecuteSemanticSearch(provider, registration, tool, arguments, cancellationToken, user).ConfigureAwait(false);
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
            var hits = await semanticSearch.Search(registration.EntityType, query, topK, minScore, cancellationToken).ConfigureAwait(false);
            var filterTask = (Task<object>)FilterSemanticHitsMethod
                .MakeGenericMethod(registration.EntityType)
                .Invoke(null, [provider, context, hits])!;
            var visibleHits = await filterTask.ConfigureAwait(false);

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

    private static async Task<object> FilterSemanticHits<TEntity>(
        IServiceProvider provider,
        EntityRequestContext context,
        IReadOnlyList<EntitySemanticHit> hits)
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

        Func<TEntity, bool>? rowFilter = context.Options.Filter is null
            ? null
            : InMemoryFilterEvaluator.Compile<TEntity>(context.Options.Filter);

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
}
