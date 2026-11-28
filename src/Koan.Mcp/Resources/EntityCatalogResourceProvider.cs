using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Json.Nodes;
using Koan.Mcp.Execution;
using Koan.Web.Authorization;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Mcp.Resources;

/// <summary>
/// P1.2 — the built-in <c>koan://entities</c> introspection resource: the catalog of MCP-projected
/// entities and their verbs, PROJECTED PER GRANT. Each entity's verbs are filtered through the SAME
/// data-layer <c>[Access]</c> gate the endpoint service enforces (via <see cref="McpEntityGate"/>),
/// and an entity with no caller-visible verb is omitted entirely (walled-means-silent) — the same projection the
/// tool surface enforces, now readable as a resource rather than inferred from the tool list.
/// </summary>
public sealed class EntityCatalogResourceProvider : IMcpResourceProvider
{
    public const string ResourceUri = "koan://entities";

    private readonly McpEntityRegistry _registry;
    private readonly Koan.Data.Core.Relationships.IRelationshipMetadata _metadata;
    private readonly IAccessGateCache _gateCache;
    private readonly IServiceScopeFactory? _scopes;

    /// <summary>SEC-0011: verbs are listed by the authorization ladder of a fresh scope from <paramref name="scopes"/>,
    /// the decision the endpoint enforces.</summary>
    public EntityCatalogResourceProvider(
        McpEntityRegistry registry,
        Koan.Data.Core.Relationships.IRelationshipMetadata metadata,
        IAccessGateCache gateCache,
        IServiceScopeFactory scopes)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _metadata = metadata ?? throw new ArgumentNullException(nameof(metadata));
        _gateCache = gateCache ?? throw new ArgumentNullException(nameof(gateCache));
        _scopes = scopes; // null only through the obsolete constructor
    }

    [Obsolete("Lists verbs by the compiled gate alone, which skips agent grants, the default decision and added authorization providers. Pass an IServiceScopeFactory (SEC-0011).")]
    public EntityCatalogResourceProvider(
        McpEntityRegistry registry,
        Koan.Data.Core.Relationships.IRelationshipMetadata metadata,
        IAccessGateCache gateCache)
        : this(registry, metadata, gateCache, scopes: null!)
    {
    }

    public IEnumerable<McpResourceDescriptor> List(ClaimsPrincipal? user)
    {
        yield return new McpResourceDescriptor(
            ResourceUri,
            "Entity catalog",
            "The entities this application projects over MCP and the verbs available to you.",
            "application/json");
    }

    public McpResourceContents? Read(string uri, ClaimsPrincipal? user)
    {
        if (!string.Equals(uri, ResourceUri, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var entities = new JsonArray();

        // Shared per-grant projection (null principal = local-trust full; concrete principal = per grant).
        using var visibility = McpVerbVisibility.For(_scopes, _gateCache, user);
        var visible = EntityProjection.Visible(_registry, _gateCache, visibility, user).GetAwaiter().GetResult();

        // AN7: edges are governed at the catalog level by target-type visibility — an edge pointing at a
        // type this grant cannot see is absent (walled-means-silent). Build the visible-type → name map once.
        var visibleByType = new Dictionary<Type, string>();
        foreach (var (registration, _, _) in visible)
        {
            visibleByType[registration.EntityType] = registration.DisplayName;
        }

        foreach (var (registration, verbs, doors) in visible)
        {
            var entity = new JsonObject
            {
                ["name"] = registration.DisplayName,
                ["description"] = registration.Attribute.Description,
                ["verbs"] = new JsonArray(verbs.Select(tool => (JsonNode?)new JsonObject
                {
                    ["name"] = tool.Name,
                    ["operation"] = tool.DomainMethod?.Name ?? (tool.TransitionVerb is not null ? $"Transition:{tool.TransitionVerb}" : tool.Operation.ToString()),
                    ["isMutation"] = tool.IsMutation
                }).ToArray()),
                // AN7: the navigable graph — edges as routes (target + via field), never verbs.
                ["edges"] = EntityEdgeProjection.For(registration.EntityType, _metadata, visibleByType)
            };

            // SEC-0005 (the Door): verbs the caller cannot invoke yet, disclosed with how to unlock them. Omitted
            // entirely (no `doors` key) unless the [Door] entity has at least one — a Wall leaves no trace.
            if (doors.Count > 0)
            {
                entity["doors"] = new JsonArray(doors.Select(door => (JsonNode?)new JsonObject
                {
                    ["name"] = door.Tool.Name,
                    ["operation"] = door.Tool.DomainMethod?.Name ?? door.Tool.Operation.ToString(),
                    ["needs"] = door.Needs
                }).ToArray());
            }

            entities.Add(entity);
        }

        var document = new JsonObject { ["entities"] = entities };
        return new McpResourceContents(ResourceUri, "application/json", McpJson.ToCompactJson(document));
    }
}
