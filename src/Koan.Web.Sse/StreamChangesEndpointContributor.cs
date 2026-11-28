using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Hosting.Registry;
using Koan.Core.Json;
using Koan.Core.Scope;
using Koan.Core.Security;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core.Pipeline;
using Koan.Web.Authorization;
using Koan.Web.Controllers;
using Koan.Web.Endpoints;
using Koan.Web.Hooks;
using Koan.Web.Hosting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;

namespace Koan.Web.Sse;

/// <summary>
/// Maps automatic SSE change-stream endpoints for every entity type marked with <see cref="StreamChangesAttribute"/>.
/// </summary>
internal sealed class StreamChangesEndpointContributor : IKoanEndpointContributor
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var controllerPrefixes = DiscoverControllerRoutes(endpoints.ServiceProvider);
        var entityTypes = DiscoverStreamedEntityTypes(controllerPrefixes.Keys);
        if (entityTypes.Count == 0)
        {
            return;
        }

        var mappedRoutes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entityType in entityTypes.OrderBy(static t => t.FullName ?? t.Name, StringComparer.Ordinal))
        {
            var attribute = entityType.GetCustomAttribute<StreamChangesAttribute>(inherit: true);
            if (attribute is null)
            {
                continue;
            }

            var route = ResolveRoute(entityType, attribute, controllerPrefixes);
            if (!mappedRoutes.Add(route))
            {
                if (!string.IsNullOrWhiteSpace(attribute.Route))
                {
                    throw new InvalidOperationException(
                        $"Duplicate [StreamChanges] SSE route '{route}' for entity '{entityType.FullName}'.");
                }

                continue;
            }

            var handlerType = typeof(EntityStreamHandler<>).MakeGenericType(entityType);
            var handler = (IEntityStreamHandler)ActivatorUtilities.CreateInstance(endpoints.ServiceProvider, handlerType);
            endpoints.MapGet(route, handler.Handle);
        }
    }

    private static Dictionary<Type, string> DiscoverControllerRoutes(IServiceProvider services)
    {
        var result = new Dictionary<Type, string>();
        var provider = services.GetService<IActionDescriptorCollectionProvider>();
        if (provider is null)
        {
            return result;
        }

        foreach (var action in provider.ActionDescriptors.Items.OfType<ControllerActionDescriptor>())
        {
            var controllerType = action.ControllerTypeInfo.AsType();
            var entityType = ExtractControllerEntityType(controllerType);
            if (entityType is null || result.ContainsKey(entityType))
            {
                continue;
            }

            var prefix = ResolveControllerPrefix(action, controllerType);
            if (!string.IsNullOrWhiteSpace(prefix))
            {
                result[entityType] = prefix;
            }
        }

        return result;
    }

    private static string? ResolveControllerPrefix(ControllerActionDescriptor action, Type controllerType)
    {
        var routeAttr = controllerType.GetCustomAttribute<RouteAttribute>(inherit: true)?.Template;
        if (!string.IsNullOrWhiteSpace(routeAttr))
        {
            return routeAttr.Replace("[controller]", action.ControllerName, StringComparison.OrdinalIgnoreCase).Trim('/');
        }

        if (string.Equals(action.MethodInfo.Name, nameof(EntityController<>.GetCollection), StringComparison.Ordinal)
            && action.AttributeRouteInfo?.Template is { Length: > 0 } template)
        {
            return template.Trim('/');
        }

        return null;
    }

    private static HashSet<Type> DiscoverStreamedEntityTypes(IEnumerable<Type> controllerEntities)
    {
        var result = new HashSet<Type>();

        void TryAdd(Type? type)
        {
            if (type is null || !type.IsClass || type.IsAbstract || type.ContainsGenericParameters)
            {
                return;
            }

            if (!typeof(IEntity).IsAssignableFrom(type))
            {
                return;
            }

            if (type.IsDefined(typeof(StreamChangesAttribute), inherit: true))
            {
                result.Add(type);
            }
        }

        foreach (var type in KoanRegistry.GetDiscoveredImplementors(typeof(IEntity)))
        {
            TryAdd(type);
        }

        foreach (var type in controllerEntities)
        {
            TryAdd(type);
        }

        foreach (var assembly in AssemblyCache.Instance.GetAllAssemblies())
        {
            Type?[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                types = ex.Types;
            }
            catch
            {
                continue;
            }

            foreach (var type in types)
            {
                TryAdd(type);
            }
        }

        return result;
    }

    private static Type? ExtractControllerEntityType(Type controllerType)
    {
        for (var baseType = controllerType.BaseType; baseType is not null; baseType = baseType.BaseType)
        {
            if (baseType.IsGenericType && baseType.GetGenericTypeDefinition() == typeof(EntityReadController<>))
            {
                var entity = baseType.GetGenericArguments()[0];
                return entity.IsGenericParameter ? null : entity;
            }
        }

        return null;
    }

    private static string ResolveRoute(
        Type entityType,
        StreamChangesAttribute attribute,
        IReadOnlyDictionary<Type, string> controllerPrefixes)
    {
        if (!string.IsNullOrWhiteSpace(attribute.Route))
        {
            return "/" + attribute.Route.Trim().TrimStart('/');
        }

        if (controllerPrefixes.TryGetValue(entityType, out var prefix) && !string.IsNullOrWhiteSpace(prefix))
        {
            return "/" + prefix.Trim('/') + "/stream";
        }

        return $"/api/{ToKebabCase(entityType.Name)}/stream";
    }

    private static string ToKebabCase(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return value;
        }

        var sb = new StringBuilder(value.Length + 4);
        foreach (var c in value)
        {
            if (char.IsUpper(c) && sb.Length > 0 && sb[^1] != '-')
            {
                sb.Append('-');
            }

            sb.Append(char.ToLowerInvariant(c));
        }

        return sb.ToString();
    }

    private interface IEntityStreamHandler
    {
        Task Handle(HttpContext httpContext);
    }

    private sealed class EntityStreamHandler<TEntity>(SseEntityChangeHub changeHub) : IEntityStreamHandler
        where TEntity : class
    {
        private static readonly Func<MemberInfo, bool> ExcludePrivileged =
            static member => member.IsDefined(typeof(PrivilegedAttribute), inherit: true);

        public async Task Handle(HttpContext httpContext)
        {
            var ct = httpContext.RequestAborted;
            var services = httpContext.RequestServices;
            var contextBuilder = services.GetRequiredService<EntityRequestContextBuilder>();
            var queryOptions = new QueryOptions();
            var requestContext = contextBuilder.Build(queryOptions, ct, httpContext, httpContext.User);

            if (requestContext.AuthenticationRejected)
            {
                await WriteDenied(httpContext, AuthorizeDecision.Challenged(), ct).ConfigureAwait(false);
                return;
            }

            var authorize = services.GetService<IAuthorize>();
            var decision = await EntityAuthorization.Decide(
                authorize,
                requestContext.User,
                EntityAuthorizeActions.Read,
                typeof(TEntity),
                ct).ConfigureAwait(false);

            if (decision is not null)
            {
                await WriteDenied(httpContext, decision, ct).ConfigureAwait(false);
                return;
            }

            Func<TEntity, bool>? rowFilter = null;
            var hooks = services.GetService<IEntityHookPipeline<TEntity>>();
            if (hooks is not null)
            {
                var hookCtx = hooks.CreateContext(requestContext);
                if (!await hooks.BuildOptions(hookCtx, queryOptions).ConfigureAwait(false))
                {
                    if (hookCtx.ShortCircuitResult is { } actionResult)
                    {
                        await actionResult.ExecuteResultAsync(new ActionContext(httpContext, new RouteData(), new()))
                            .ConfigureAwait(false);
                    }
                    else
                    {
                        await WriteProblem(
                            httpContext,
                            new Problem(StatusCodes.Status403Forbidden, "This isn't open to you."),
                            ct).ConfigureAwait(false);
                    }

                    return;
                }
            }

            var effectiveFilter = Filter.And(queryOptions.Filter, Koan.Web.Context.WebContext.CurrentReadFilter(typeof(TEntity)));
            if (effectiveFilter is not null)
            {
                try
                {
                    Filter.RequireRowOnly(effectiveFilter, "SSE entity change filtering");
                    rowFilter = InMemoryFilterEvaluator.Compile<TEntity>(effectiveFilter);
                }
                catch (NotSupportedException ex)
                {
                    await WriteProblem(
                        httpContext,
                        new Problem(StatusCodes.Status403Forbidden, ex.Message),
                        ct).ConfigureAwait(false);
                    return;
                }
            }

            IReadOnlyList<ScopeBinding> subscriberScope;
            try
            {
                var scopePlan = services.GetService<ScopePlan>();
                subscriberScope = scopePlan is null || scopePlan.IsEmpty
                    ? Array.Empty<ScopeBinding>()
                    : scopePlan.For(typeof(TEntity)).Bind("sse.stream");
            }
            catch (ScopeRequiredException ex)
            {
                await WriteProblem(httpContext, new Problem(StatusCodes.Status403Forbidden, ex.Message), ct)
                    .ConfigureAwait(false);
                return;
            }

            var baseFieldAccess = await FieldAccess.Prepare(
                typeof(TEntity),
                services,
                requestContext.User,
                ct,
                excludeOutput: ExcludePrivileged).ConfigureAwait(false);
            var baseEntityJsonOptions = baseFieldAccess.CreateSerializerOptions(KoanJson.WireOptions);
            var subtypeOptionsCache = new ConcurrentDictionary<Type, JsonSerializerOptions>();
            subtypeOptionsCache[typeof(TEntity)] = baseEntityJsonOptions;

            var readerKey = AuthSubject.Id(requestContext.User) is { Length: > 0 } subjectId
                ? $"user:{subjectId}"
                : $"anon:{httpContext.Connection.RemoteIpAddress?.ToString() ?? "local"}";

            var hub = changeHub.For(typeof(TEntity));
            using var connection = hub.Open(readerKey, httpContext.Abort);
            if (connection is null)
            {
                await WriteProblem(
                    httpContext,
                    new Problem(StatusCodes.Status429TooManyRequests, "Too many open SSE streams."),
                    ct).ConfigureAwait(false);
                return;
            }

            var sseResult = Sse.Stream(StreamEnvelopes(
                connection,
                subscriberScope,
                rowFilter,
                services,
                requestContext.User,
                subtypeOptionsCache,
                ct));

            try
            {
                await sseResult.ExecuteAsync(httpContext).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Client disconnected cleanly.
            }
        }

        private static async IAsyncEnumerable<SseEnvelope> StreamEnvelopes(
            SseConnection<EntityChange> connection,
            IReadOnlyList<ScopeBinding> subscriberScope,
            Func<TEntity, bool>? rowFilter,
            IServiceProvider services,
            ClaimsPrincipal principal,
            ConcurrentDictionary<Type, JsonSerializerOptions> optionsCache,
            [EnumeratorCancellation] CancellationToken ct)
        {
            await foreach (var change in connection.Queue.ReadAllAsync(ct).ConfigureAwait(false))
            {
                if (!MatchesScope(subscriberScope, change.ScopeBindings))
                {
                    continue;
                }

                if (rowFilter is not null)
                {
                    if (change.Entity is not TEntity typedEntity || !rowFilter(typedEntity))
                    {
                        continue;
                    }
                }

                JsonNode? entityNode = null;
                var runtimeType = change.Entity?.GetType() ?? change.EntityType;
                if (change.Entity is not null)
                {
                    if (!optionsCache.TryGetValue(runtimeType, out var jsonOptions))
                    {
                        var access = await FieldAccess.Prepare(
                            runtimeType,
                            services,
                            principal,
                            ct,
                            excludeOutput: ExcludePrivileged).ConfigureAwait(false);
                        jsonOptions = access.CreateSerializerOptions(KoanJson.WireOptions);
                        optionsCache[runtimeType] = jsonOptions;
                    }

                    entityNode = JsonSerializer.SerializeToNode(change.Entity, runtimeType, jsonOptions);
                }

                var eventName = change.Kind == EntityChangeKind.Upserted ? "upserted" : "deleted";
                var payload = JsonSerializer.Serialize(new
                {
                    entity = runtimeType.Name,
                    kind = eventName,
                    key = change.Key,
                    data = entityNode
                }, KoanJson.WireOptions);

                yield return new SseEnvelope(eventName, payload);
            }
        }

        private static bool MatchesScope(
            IReadOnlyList<ScopeBinding> subscriber,
            IReadOnlyList<ScopeBinding> change)
        {
            if (subscriber.Count != change.Count)
            {
                return false;
            }

            for (var i = 0; i < subscriber.Count; i++)
            {
                var expected = subscriber[i];
                var found = false;
                for (var j = 0; j < change.Count; j++)
                {
                    var candidate = change[j];
                    if (candidate.Grade == expected.Grade
                        && string.Equals(candidate.DimensionId, expected.DimensionId, StringComparison.Ordinal)
                        && string.Equals(candidate.Value, expected.Value, StringComparison.Ordinal))
                    {
                        found = true;
                        break;
                    }
                }

                if (!found)
                {
                    return false;
                }
            }

            return true;
        }

        private static Task WriteDenied(HttpContext httpContext, AuthorizeDecision decision, CancellationToken ct)
        {
            var problem = decision switch
            {
                AuthorizeDecision.Absent => new Problem(StatusCodes.Status404NotFound, "Nothing matched that."),
                AuthorizeDecision.Challenge => new Problem(StatusCodes.Status401Unauthorized, "Sign in to do this."),
                AuthorizeDecision.Refuse refuse => new Problem(StatusCodes.Status403Forbidden, refuse.Reason.Text, refuse.Reason.Word),
                _ => new Problem(StatusCodes.Status403Forbidden, "This isn't open to you.")
            };

            if (problem.Status == StatusCodes.Status401Unauthorized
                && !httpContext.Response.Headers.ContainsKey(HeaderNames.WWWAuthenticate))
            {
                foreach (var challenge in httpContext.RequestServices.GetServices<IChallenge>())
                {
                    httpContext.Response.Headers.Append(HeaderNames.WWWAuthenticate, challenge.For(httpContext));
                }
            }

            return WriteProblem(httpContext, problem, ct);
        }

        private static Task WriteProblem(HttpContext httpContext, Problem problem, CancellationToken ct)
        {
            httpContext.Response.StatusCode = problem.Status;
            httpContext.Response.ContentType = "application/problem+json";
            return JsonSerializer.SerializeAsync(httpContext.Response.Body, problem, KoanJson.WireOptions, ct);
        }
    }
}
