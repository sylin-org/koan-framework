using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using Koan.Data.Abstractions;
using Koan.Data.Core.Lifecycle;
using Koan.Mcp.Execution;
using Koan.Mcp.Options;
using Koan.Mcp.Schema;
using Koan.Web.Authorization;
using Koan.Web.Controllers;
using Koan.Web.Endpoints;
using Microsoft.Extensions.Logging;

namespace Koan.Mcp;

/// <summary>
/// Converts entity descriptors into MCP tool definitions.
/// </summary>
public sealed class DescriptorMapper
{
    private static readonly HashSet<EntityEndpointOperationKind> MutationKinds = new()
    {
        EntityEndpointOperationKind.Upsert,
        EntityEndpointOperationKind.UpsertMany,
        EntityEndpointOperationKind.Delete,
        EntityEndpointOperationKind.DeleteMany,
        EntityEndpointOperationKind.DeleteByQuery,
        EntityEndpointOperationKind.DeleteAll,
        EntityEndpointOperationKind.Patch
    };

    private readonly SchemaBuilder _schemaBuilder;
    private readonly ILogger<DescriptorMapper> _logger;

    public DescriptorMapper(SchemaBuilder schemaBuilder, ILogger<DescriptorMapper> logger)
    {
        _schemaBuilder = schemaBuilder ?? throw new ArgumentNullException(nameof(schemaBuilder));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public IReadOnlyList<McpToolDefinition> Map(
        Type entityType,
        Type keyType,
        EntityEndpointDescriptor descriptor,
        McpEntityAttribute attribute,
        McpEntityOverride? entityOverride,
        string displayName,
        Type? toolsetType = null,
        Type? controllerType = null,
        IEntitySemanticSearchProvider? semanticSearchProvider = null,
        IEntitySearchProvider? searchProvider = null,
        IEntityStateMachineCatalog? stateMachineCatalog = null)
    {
        if (entityType is null) throw new ArgumentNullException(nameof(entityType));
        if (keyType is null) throw new ArgumentNullException(nameof(keyType));
        if (descriptor is null) throw new ArgumentNullException(nameof(descriptor));
        if (attribute is null) throw new ArgumentNullException(nameof(attribute));
        if (string.IsNullOrWhiteSpace(displayName)) throw new ArgumentException("Display name is required.", nameof(displayName));

        var allowMutations = entityOverride?.AllowMutations ?? attribute.AllowMutations;

        // ARCH-0092 §H: an EntityToolset<T> realization may tune its built-in verbs via class attributes —
        // [ToolHidden(op)] removes a verb absolutely; [ToolDescription(op, text)] overrides the template.
        var hidden = ReadHidden(toolsetType);
        var descriptionOverrides = ReadDescriptionOverrides(toolsetType);
        var controllerSurface = controllerType is null ? null : ControllerSurface.Inspect(controllerType);

        var tools = new List<McpToolDefinition>();

        foreach (var operation in descriptor.Operations)
        {
            if (hidden is not null && hidden.Contains(operation.Kind))
            {
                continue;
            }

            MethodInfo? controllerAction = null;
            EntityOperation? controllerOperation = null;
            if (controllerSurface is not null)
            {
                if (!controllerSurface.Operations.TryGetValue(operation.Kind, out controllerAction))
                {
                    _logger.LogDebug(
                        "Skipping operation {Operation} for entity {Entity} because controller {Controller} does not expose it.",
                        operation.Kind,
                        entityType.FullName,
                        controllerSurface.ControllerType.Name);
                    continue;
                }

                controllerOperation = EntityOperation.Of(controllerAction, controllerSurface.ControllerType);
            }

            var isMutation = MutationKinds.Contains(operation.Kind);
            if (isMutation && !allowMutations)
            {
                _logger.LogDebug("Skipping mutation operation {Operation} for entity {Entity} because mutations are disabled.", operation.Kind, entityType.FullName);
                continue;
            }

            var toolName = BuildToolName(displayName, attribute.ToolPrefix, operation.Kind);
            var jsonSchema = _schemaBuilder.BuildParametersSchema(
                entityType,
                keyType,
                descriptor,
                operation,
                attribute,
                entityOverride,
                controllerType,
                controllerOperation);
            var description = descriptionOverrides is not null && descriptionOverrides.TryGetValue(operation.Kind, out var overridden)
                ? overridden
                : BuildDescription(attribute.Description, operation.Kind, displayName);

            tools.Add(new McpToolDefinition(
                toolName,
                displayName,
                operation.Kind,
                jsonSchema,
                operation.ReturnsCollection,
                isMutation,
                description,
                IsSemanticSearch: false,
                ControllerAction: controllerAction,
                ControllerOperation: controllerOperation
            ));
        }

        if (semanticSearchProvider is not null && semanticSearchProvider.CanSearch(entityType))
        {
            var canReadSearch = tools.Any(t => t.Operation is EntityEndpointOperationKind.Collection or EntityEndpointOperationKind.Query)
                                || controllerSurface?.SearchAction is not null;

            if (canReadSearch)
            {
                var searchName = CustomTools.ToolName.Of(attribute.ToolPrefix, displayName, "semantic_search");
                var focus = string.IsNullOrWhiteSpace(attribute.Description) ? displayName : attribute.Description;
                var searchAction = controllerSurface?.SearchAction;
                var searchOp = searchAction is not null && controllerSurface is not null
                    ? EntityOperation.Of(searchAction, controllerSurface.ControllerType)
                    : null;

                tools.Add(new McpToolDefinition(
                    searchName,
                    displayName,
                    EntityEndpointOperationKind.Query,
                    _schemaBuilder.BuildSemanticSearchSchema(),
                    ReturnsCollection: true,
                    IsMutation: false,
                    Description: $"Semantic similarity search across {focus} records.",
                    IsSemanticSearch: true,
                    ControllerAction: searchAction,
                    ControllerOperation: searchOp
                ));
            }
        }

        if (searchProvider is not null
            && Koan.Data.Core.Model.EntityDescriptor.TryFor(entityType, out var searchDescriptor)
            && searchDescriptor.Search is not null
            && searchProvider.CanSearch(entityType))
        {
            var canReadSearch = tools.Any(t => t.Operation is EntityEndpointOperationKind.Collection or EntityEndpointOperationKind.Query)
                                || controllerSurface?.SearchAction is not null;

            if (canReadSearch)
            {
                var searchName = CustomTools.ToolName.Of(attribute.ToolPrefix, displayName, "search");
                var focus = string.IsNullOrWhiteSpace(attribute.Description) ? displayName : attribute.Description;
                var searchAction = controllerSurface?.SearchAction;
                var searchOp = searchAction is not null && controllerSurface is not null
                    ? EntityOperation.Of(searchAction, controllerSurface.ControllerType)
                    : null;

                tools.Add(new McpToolDefinition(
                    searchName,
                    displayName,
                    EntityEndpointOperationKind.Query,
                    _schemaBuilder.BuildSearchSchema(),
                    ReturnsCollection: true,
                    IsMutation: false,
                    Description: $"Search across {focus} records.",
                    IsSemanticSearch: false,
                    ControllerAction: searchAction,
                    ControllerOperation: searchOp,
                    IsSearch: true
                ));
            }
        }

        // Domain verbs: public, non-static, non-generic instance methods declared on the entity carrying [Mcp(...)].
        foreach (var method in entityType.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
        {
            if (method.IsSpecialName || method.IsGenericMethod || method.IsGenericMethodDefinition)
            {
                continue;
            }

            var verbAttr = method.GetCustomAttribute<McpAttribute>(inherit: true);
            if (verbAttr is null)
            {
                continue;
            }

            var verbIsMutation = IsDomainVerbMutation(method);
            if (verbIsMutation && !allowMutations)
            {
                _logger.LogDebug(
                    "Skipping domain verb {Method} on entity {Entity} because mutations are disabled.",
                    method.Name,
                    entityType.FullName);
                continue;
            }

            var verbPart = string.IsNullOrWhiteSpace(verbAttr.Name) ? method.Name : verbAttr.Name.Trim();
            var verbToolName = CustomTools.ToolName.Of(attribute.ToolPrefix, displayName, verbPart);
            var verbDescription = !string.IsNullOrWhiteSpace(verbAttr.Description)
                ? verbAttr.Description.Trim()
                : method.GetCustomAttribute<DescriptionAttribute>(inherit: true)?.Description
                  ?? $"Execute {method.Name} on {displayName}.";
            var verbSchema = _schemaBuilder.BuildDomainVerbSchema(entityType, keyType, method);

            tools.Add(new McpToolDefinition(
                verbToolName,
                displayName,
                EntityEndpointOperationKind.None,
                verbSchema,
                ReturnsCollection: false,
                IsMutation: verbIsMutation,
                Description: verbDescription,
                IsSemanticSearch: false,
                ControllerAction: null,
                ControllerOperation: null,
                DomainMethod: method));
        }

        // State transition verbs: auto-projected from Lifecycle.States(...) when mutations are enabled
        // and the controller is not restricted via [Declared] / [ExplicitEndpoints].
        if (allowMutations
            && stateMachineCatalog is not null
            && (controllerSurface is null || (!controllerSurface.IsRestrictedToOverrides && IsWriteController(controllerSurface.ControllerType))))
        {
            var transitionAction = controllerType?.GetMethod(
                nameof(EntityWriteController<IEntity>.ExecuteStateTransition),
                BindingFlags.Public | BindingFlags.Instance);
            var focus = string.IsNullOrWhiteSpace(attribute.Description) ? displayName : attribute.Description;

            foreach (var group in stateMachineCatalog.StateMachines
                         .SelectMany(static m => m.Transitions)
                         .Where(static t => !string.IsNullOrWhiteSpace(t.Verb))
                         .GroupBy(static t => t.Verb, StringComparer.OrdinalIgnoreCase))
            {
                var rules = group.ToArray();
                var verb = rules[0].Verb;
                var transitionToolName = CustomTools.ToolName.Of(attribute.ToolPrefix, displayName, verb);
                if (tools.Any(t => string.Equals(t.Name, transitionToolName, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                string? transitionAccess = null;
                if (rules.All(static r => !string.IsNullOrWhiteSpace(r.Access)))
                {
                    var distinctAccess = rules.Select(static r => r.Access!.Trim()).Distinct(StringComparer.Ordinal).ToArray();
                    transitionAccess = distinctAccess.Length == 1 ? distinctAccess[0] : string.Join(", ", distinctAccess);
                }

                var targetStates = rules
                    .Select(static r => r.ToState?.ToString())
                    .Where(static s => !string.IsNullOrWhiteSpace(s))
                    .Distinct(StringComparer.Ordinal)
                    .ToArray();
                var transitionDescription = targetStates.Length > 0
                    ? $"Transition {focus} via '{verb}' (to {string.Join(", ", targetStates)})."
                    : $"Transition {focus} via '{verb}'.";
                var transitionSchema = _schemaBuilder.BuildTransitionSchema(entityType, keyType, verb, descriptor, attribute, entityOverride);

                tools.Add(new McpToolDefinition(
                    transitionToolName,
                    displayName,
                    EntityEndpointOperationKind.Transition,
                    transitionSchema,
                    ReturnsCollection: false,
                    IsMutation: true,
                    Description: transitionDescription,
                    IsSemanticSearch: false,
                    ControllerAction: transitionAction,
                    ControllerOperation: null,
                    DomainMethod: null,
                    IsSearch: false,
                    TransitionVerb: verb,
                    TransitionAccess: transitionAccess));
            }
        }

        return tools;
    }

    private static bool IsWriteController(Type controllerType)
    {
        for (var type = controllerType; type is not null; type = type.BaseType)
        {
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(EntityWriteController<>))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsDomainVerbMutation(MethodInfo method)
    {
        if (method.IsDefined(typeof(McpReadOnlyAttribute), inherit: true))
        {
            return false;
        }

        if (method.GetCustomAttribute<AccessAttribute>(inherit: true) is { } access
            && access.Read is not null
            && access.Write is null
            && access.All is null
            && access.Remove is null)
        {
            return false;
        }

        return true;
    }

    private static HashSet<EntityEndpointOperationKind>? ReadHidden(Type? toolsetType)
    {
        if (toolsetType is null) return null;
        var hidden = new HashSet<EntityEndpointOperationKind>();
        foreach (var attr in toolsetType.GetCustomAttributes(typeof(ToolHiddenAttribute), inherit: true))
        {
            hidden.Add(((ToolHiddenAttribute)attr).Operation);
        }
        return hidden.Count == 0 ? null : hidden;
    }

    private static Dictionary<EntityEndpointOperationKind, string>? ReadDescriptionOverrides(Type? toolsetType)
    {
        if (toolsetType is null) return null;
        Dictionary<EntityEndpointOperationKind, string>? overrides = null;
        foreach (var attr in toolsetType.GetCustomAttributes(typeof(ToolDescriptionAttribute), inherit: true))
        {
            var description = (ToolDescriptionAttribute)attr;
            (overrides ??= new())[description.Operation] = description.Description; // last write wins
        }
        return overrides;
    }

    private static string BuildToolName(string displayName, string? prefix, EntityEndpointOperationKind operation)
        => CustomTools.ToolName.Of(prefix, displayName, operation switch
        {
            EntityEndpointOperationKind.GetNew => "new",
            _ => operation.ToString()
        });

    private static string BuildDescription(string? entityDescription, EntityEndpointOperationKind operation, string displayName)
    {
        var focus = string.IsNullOrWhiteSpace(entityDescription) ? displayName : entityDescription;

        return operation switch
        {
            EntityEndpointOperationKind.Collection => $"List {focus} records with paging, filtering, and shaping.",
            EntityEndpointOperationKind.Query => $"Run an advanced query against {focus} records.",
            EntityEndpointOperationKind.GetNew => $"Fetch server defaults for a new {focus} instance.",
            EntityEndpointOperationKind.GetById => $"Retrieve a {focus} by identifier.",
            EntityEndpointOperationKind.Upsert => $"Insert or update a {focus} record.",
            EntityEndpointOperationKind.UpsertMany => $"Insert or update many {focus} records.",
            EntityEndpointOperationKind.Delete => $"Delete a {focus} by identifier.",
            EntityEndpointOperationKind.DeleteMany => $"Delete multiple {focus} records by identifier.",
            EntityEndpointOperationKind.DeleteByQuery => $"Delete {focus} records matching a query expression.",
            EntityEndpointOperationKind.DeleteAll => $"Delete all {focus} records.",
            EntityEndpointOperationKind.Patch => $"Apply a JSON Patch document to a {focus} record.",
            _ => $"Execute {operation} for {focus}."
        };
    }
}
