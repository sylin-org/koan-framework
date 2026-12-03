using System.Reflection;
using Koan.Core;
using Koan.Core.Composition;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Provenance;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Core;
using Koan.Data.Core.Lifecycle;
using Koan.Data.Core.Model;
using Koan.Web.Admin.Contracts;
using Koan.Web.Admin.Infrastructure;
using Koan.Web.Admin.Options;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Koan.Web.Admin.Controllers;

[ServiceFilter(typeof(KoanAdminAuthorizationFilter))]
[Route(KoanAdminRouteConvention.StudioPlaceholder)]
[ApiExplorerSettings(IgnoreApi = true)]
public sealed class KoanStudioController(
    IOptions<KoanAdminOptions> options,
    IHostEnvironment environment,
    IEnumerable<IEntityStateMachineCatalog>? stateMachines = null) : Controller
{
    private const string CapabilitiesRoute = "studio/capabilities";

    [HttpGet("")]
    public IActionResult Index()
    {
        if (!IsActive())
        {
            return NotFound();
        }

        if (!KoanAdminUiAssetProvider.TryGetAsset("studio/index.html", out var content, out var contentType))
        {
            return NotFound();
        }

        var studioRoute = KoanAdminPathUtility.NormalizeStudioRoute(options.Value.StudioRoute);
        if (!string.Equals(studioRoute, KoanAdminDefaults.StudioRoute, StringComparison.Ordinal))
        {
            content = content
                .Replace("/_koan/studio/", $"/{studioRoute}/studio/", StringComparison.Ordinal)
                .Replace("data-studio-root=\"/_koan\"", $"data-studio-root=\"/{studioRoute}\"", StringComparison.Ordinal);
        }

        Response.Headers.CacheControl = "no-store";
        return Content(content, contentType);
    }

    [HttpGet("studio/{**asset}")]
    public IActionResult Assets(string? asset)
    {
        if (!IsActive())
        {
            return NotFound();
        }

        if (string.IsNullOrWhiteSpace(asset))
        {
            return NotFound();
        }

        var normalized = asset.TrimStart('/');
        if (!KoanAdminUiAssetProvider.TryGetAsset($"studio/{normalized}", out var content, out var contentType))
        {
            return NotFound();
        }

        Response.Headers.CacheControl = "no-store";
        return Content(content, contentType);
    }

    [HttpGet("studio/context")]
    public ActionResult<KoanStudioContextResponse> GetContext(CancellationToken cancellationToken)
    {
        if (!IsActive())
        {
            return NotFound();
        }

        cancellationToken.ThrowIfCancellationRequested();

        var snapshot = options.Value;
        var adminRoutes = KoanAdminPathUtility.BuildMap(snapshot.PathPrefix);
        var studioRoute = KoanAdminPathUtility.NormalizeStudioRoute(snapshot.StudioRoute);

        var endpoints = new KoanStudioEndpoints(
            StudioUrl: $"/{studioRoute}",
            AdminUiUrl: $"{adminRoutes.RootPath}/",
            AdminStatusUrl: adminRoutes.StatusPath,
            AdminHealthUrl: adminRoutes.HealthPath,
            FactsUrl: "/.well-known/Koan/facts",
            ClientMjsUrl: "/_koan/client.mjs",
            ClientDtsUrl: "/_koan/client.d.ts",
            OpenApiUrl: "/openapi/v1.json",
            SwaggerUrl: "/swagger",
            McpMapUrl: "/mcp/map.json")
        {
            SchemaUrl = $"/{studioRoute}/studio/schema",
            CapabilitiesUrl = $"/{studioRoute}/{CapabilitiesRoute}"
        };

        var catalogs = (stateMachines ?? [])
            .GroupBy(static c => c.EntityType)
            .ToDictionary(static g => g.Key, static g => g.First());

        var entities = DiscoverEntities(catalogs, cancellationToken);

        Response.Headers.CacheControl = "no-store";
        return Ok(new KoanStudioContextResponse(
            DateTimeOffset.UtcNow,
            KoanEnv.CurrentSnapshot,
            endpoints,
            entities));
    }

    /// <summary>
    /// How one Entity binds its store's schema on its active route (DATA-0183). Catalog metadata only: no row, no
    /// sample, no count, no DDL, no readiness and no provisioning. Development-only, like every Studio route.
    /// </summary>
    [HttpGet("studio/schema")]
    public async Task<ActionResult<SchemaInvestigationReport>> GetSchema([FromQuery] string? entity, CancellationToken cancellationToken)
    {
        if (!IsActive())
        {
            return NotFound();
        }

        if (string.IsNullOrWhiteSpace(entity) || !EntitySchemaInvestigation.TryResolve(entity, out var type))
        {
            return NotFound();
        }

        var report = await EntitySchemaInvestigation.Investigate(type, cancellationToken);
        Response.Headers.CacheControl = "no-store";
        return Ok(report);
    }

    /// <summary>
    /// The "Capabilities &amp; Needs" projection: the module identities this host composed and every outcome intent
    /// and recipe from the embedded catalog with its status here. Module identities and catalog text only: no
    /// configuration values, connection strings or secrets. Development-only, like every Studio route.
    /// </summary>
    [HttpGet(CapabilitiesRoute)]
    public ActionResult<KoanStudioCapabilitiesResponse> GetCapabilities(CancellationToken cancellationToken)
    {
        if (!IsActive())
        {
            return NotFound();
        }

        cancellationToken.ThrowIfCancellationRequested();

        // The composed identities, from the public koan.lock sources: the module names the retained KoanModules
        // report into provenance, plus the build-observed reference manifest (direct references by raw and
        // canonical identity, and both ends of every dependency edge) that koan.lock records as direct references.
        // Packages without a KoanModule (meta-packages, native assets, testing kits) appear only through the
        // manifest. Identities only: no configuration values, connection strings or secrets.
        var services = HttpContext.RequestServices;
        var provenance = services.GetService<IProvenanceRegistry>()?.CurrentSnapshot
                         ?? KoanEnv.Provenance;
        var composedModules = new List<string>(provenance.Pillars
            .SelectMany(static pillar => pillar.Modules)
            .Select(static module => module.Name));

        if (services.GetService<KoanApplicationReferenceManifest>() is { IsPresent: true } manifest)
        {
            foreach (var reference in manifest.DirectReferences)
            {
                composedModules.Add(reference.RawIdentity);
                composedModules.Add(reference.CanonicalIdentity);
            }

            foreach (var dependency in manifest.Dependencies)
            {
                composedModules.Add(dependency.Owner);
                composedModules.Add(dependency.Dependency);
            }
        }

        var response = KoanStudioCapabilityProjector.Project(KoanOutcomeCatalog.Shared, composedModules);
        Response.Headers.CacheControl = "no-store";
        return Ok(response);
    }

    private bool IsActive()
        => KoanEnv.Gate.DevelopmentOnly(environment)
           && options.Value.Enabled
           && options.Value.StudioEnabled;

    private static IReadOnlyList<KoanStudioEntityDescriptor> DiscoverEntities(
        IReadOnlyDictionary<Type, IEntityStateMachineCatalog> catalogs,
        CancellationToken cancellationToken)
    {
        var assemblies = new HashSet<Assembly>(AssemblyCache.Instance.GetAllAssemblies());
        if (Assembly.GetEntryAssembly() is { } entryAssembly)
        {
            assemblies.Add(entryAssembly);
        }

        foreach (var entityType in catalogs.Keys)
        {
            assemblies.Add(entityType.Assembly);
        }

        var discoveredTypes = new HashSet<Type>();
        foreach (var assembly in assemblies)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var type in SafeGetTypes(assembly))
            {
                if (type is not { IsClass: true, IsAbstract: false, ContainsGenericParameters: false })
                {
                    continue;
                }

                if (!typeof(IEntity).IsAssignableFrom(type))
                {
                    continue;
                }

                if (!ImplementsGenericEntity(type))
                {
                    continue;
                }

                discoveredTypes.Add(type);
            }
        }

        var descriptors = new List<KoanStudioEntityDescriptor>(discoveredTypes.Count);
        foreach (var entityType in discoveredTypes
                     .OrderBy(static t => t.Name, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(static t => t.FullName, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!EntityDescriptor.TryFor(entityType, out var shape))
            {
                continue;
            }

            if (TryDescribeEntity(entityType, shape, catalogs, out var descriptor))
            {
                descriptors.Add(descriptor);
            }
        }

        return descriptors;
    }

    private static bool TryDescribeEntity(
        Type entityType,
        EntityDescriptor shape,
        IReadOnlyDictionary<Type, IEntityStateMachineCatalog> catalogs,
        out KoanStudioEntityDescriptor descriptor)
    {
        try
        {
            var parents = shape.Parents
                .Select(static edge => new KoanStudioParentEdge(
                    edge.Name,
                    edge.Parent!.Name,
                    edge.Parent.FullName ?? edge.Parent.Name,
                    edge.OnDelete.ToString()))
                .ToArray();

            var aliases = shape.Members
                .Where(static member => member.PriorNames.Count > 0)
                .Select(static member => new KoanStudioRenamedAlias(member.Name, member.PriorNames))
                .ToArray();

            var properties = entityType
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(static prop => prop.CanRead && prop.GetIndexParameters().Length == 0)
                .ToArray();

            // Inspect declared property metadata only; never read instance values.
            var sensitiveFields = properties
                .Select(static prop => new { Property = prop, Policy = FieldPolicy.Resolve(prop) })
                .Where(static entry => entry.Policy.IsPrivileged)
                .Select(static entry => new KoanStudioFieldPolicy(
                    entry.Property.Name,
                    FormatTypeName(entry.Property.PropertyType),
                    entry.Policy.IsPrivileged,
                    entry.Policy.Wire.ToString(),
                    entry.Policy.EncryptAtRest,
                    entry.Policy.Category?.Name))
                .ToArray();

            var machines = catalogs.TryGetValue(entityType, out var catalog)
                ? catalog.StateMachines
                    .Select(static sm => new KoanStudioStateMachine(
                        sm.StatePropertyName,
                        FormatTypeName(sm.StateType),
                        sm.InitialStates.Select(FormatStateValue).ToArray(),
                        sm.Transitions
                            .Select(static t => new KoanStudioStateTransition(
                                t.Verb,
                                t.FromStates.Select(FormatStateValue).ToArray(),
                                FormatStateValue(t.ToState),
                                t.Access,
                                t.HasGuard))
                            .ToArray()))
                    .ToArray()
                : [];

            descriptor = new KoanStudioEntityDescriptor(
                entityType.Name,
                entityType.FullName ?? entityType.Name,
                FormatTypeName(shape.KeyType),
                shape.Identity.Name,
                shape.IsAudited,
                shape.IsSoftDelete,
                properties.Length,
                parents,
                shape.HasRenamedMembers,
                aliases,
                sensitiveFields,
                machines);
            return true;
        }
        catch
        {
            descriptor = null!;
            return false;
        }
    }

    private static bool ImplementsGenericEntity(Type type)
        => type.GetInterfaces().Any(static i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEntity<>));

    private static Type[] SafeGetTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.Where(static t => t is not null).Cast<Type>().ToArray();
        }
        catch
        {
            return [];
        }
    }

    private static string FormatTypeName(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type);
        if (underlying is not null)
        {
            return $"{FormatTypeName(underlying)}?";
        }

        if (type == typeof(string)) return "string";
        if (type == typeof(int)) return "int";
        if (type == typeof(long)) return "long";
        if (type == typeof(bool)) return "bool";
        if (type == typeof(Guid)) return "Guid";
        return type.Name;
    }

    private static string FormatStateValue(object? value)
        => value?.ToString() ?? "";
}
