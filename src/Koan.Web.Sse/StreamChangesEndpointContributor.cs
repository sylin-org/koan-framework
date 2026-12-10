using System.Diagnostics;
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
using Koan.Data.Core.Commands;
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

        var controllerPrefixes = DiscoverControllerRoutes(endpoints.ServiceProvider, out var controllers);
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
            var mapped = endpoints.MapGet(route, handler.Handle);
            if (controllers.TryGetValue(entityType, out var controller))
            {
                ApplyControllerAuthorization(mapped, controller);
            }
        }
    }

    /// <summary>
    /// The stream is a minimal-API endpoint outside the MVC filter pipeline, so the entity controller's ASP.NET authorization
    /// declaration (<c>[Authorize]</c> policies and roles, <c>[AllowAnonymous]</c>) is copied onto it as endpoint metadata,
    /// where the host's authorization middleware enforces it before the handler runs.
    /// </summary>
    private static void ApplyControllerAuthorization(IEndpointConventionBuilder endpoint, Type controller)
    {
        if (controller.GetCustomAttributes(inherit: true).OfType<Microsoft.AspNetCore.Authorization.IAllowAnonymous>().Any())
        {
            endpoint.Add(static builder => builder.Metadata.Add(new Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute()));
            return;
        }

        var authorize = controller.GetCustomAttributes(inherit: true)
            .OfType<Microsoft.AspNetCore.Authorization.IAuthorizeData>()
            .ToArray();
        if (authorize.Length == 0)
        {
            return;
        }

        endpoint.Add(builder =>
        {
            foreach (var data in authorize)
            {
                builder.Metadata.Add(data);
            }
        });
    }

    private static Dictionary<Type, string> DiscoverControllerRoutes(IServiceProvider services, out Dictionary<Type, Type> controllers)
    {
        var result = new Dictionary<Type, string>();
        controllers = new Dictionary<Type, Type>();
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

            controllers.TryAdd(entityType, controllerType);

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
        where TEntity : class, IEntity
    {
        // A stream re-admits its caller on this interval, so a revoked or narrowed caller stops receiving within it.
        private static readonly TimeSpan ReadmitEvery = TimeSpan.FromSeconds(60);

        public async Task Handle(HttpContext httpContext)
        {
            var ct = httpContext.RequestAborted;
            var services = httpContext.RequestServices;

            var admission = await services.GetRequiredService<IEntityGate>()
                .Admit<TEntity>(httpContext.User, EntityAuthorizeActions.Read, ct).ConfigureAwait(false);
            if (admission.Admitted is not { } admitted)
            {
                await WriteRefused(httpContext, admission.Refused!, ct).ConfigureAwait(false);
                return;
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

            var readerKey = AuthSubject.Id(admitted.Caller) is { Length: > 0 } subjectId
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
                admitted,
                services,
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
            Admitted<TEntity> admitted,
            IServiceProvider services,
            [EnumeratorCancellation] CancellationToken ct)
        {
            // A change stream pushes rows the caller did not ask for one by one, so it is stricter than a REST read: no
            // privileged member leaves on it, whatever its wire policy. Options are built per runtime type, on first use.
            var optionsCache = new Dictionary<Type, JsonSerializerOptions>();
            var admittedAt = Stopwatch.GetTimestamp();

            await foreach (var change in connection.Queue.ReadAllAsync(ct).ConfigureAwait(false))
            {
                if (Stopwatch.GetElapsedTime(admittedAt) >= ReadmitEvery)
                {
                    // A caller whose access was revoked stops here; one whose access narrowed is judged anew below.
                    if ((await admitted.Readmit(ct).ConfigureAwait(false)).Admitted is not { } renewed)
                    {
                        yield break;
                    }

                    admitted = renewed;
                    admittedAt = Stopwatch.GetTimestamp();
                    optionsCache.Clear();
                }

                if (!MatchesScope(subscriberScope, change.ScopeBindings))
                {
                    continue;
                }

                // A removal that carries no row cannot be tested against a row filter, so it reaches only a reader whose read
                // scope is open and holds no filter at all (request-option hooks such as tenant narrowing included); any
                // narrowing withholds it.
                bool reached;
                if (change.Entity is TEntity typedEntity)
                {
                    reached = await admitted.Reaches(typedEntity, ct).ConfigureAwait(false);
                }
                else if (change.Entity is null)
                {
                    var readScope = await admitted.ReadScope().ConfigureAwait(false);
                    reached = readScope.Open && readScope.Filter is null && admitted.Rows is null;
                }
                else
                {
                    reached = false;
                }
                if (!reached)
                {
                    continue;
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
                            admitted.Caller,
                            ct,
                            excludeOutput: static member => FieldPolicy.Resolve(member).IsPrivileged).ConfigureAwait(false);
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

        private static Task WriteRefused(HttpContext httpContext, Reason reason, CancellationToken ct)
        {
            var problem = new Problem(
                Answers.Status(httpContext, reason),
                reason.Kind == ReasonKind.Absent ? Answers.Nothing : reason.Text,
                reason.Word);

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
