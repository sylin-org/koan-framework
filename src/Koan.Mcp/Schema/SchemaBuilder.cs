using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Koan.AI;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Mcp.Options;
using Koan.Mcp;
using Koan.Web.Controllers;
using Koan.Web.Endpoints;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using static Koan.Mcp.Schema.SchemaExtensions;

namespace Koan.Mcp.Schema;

/// <summary>
/// Builds JSON Schema payloads for MCP tool definitions.
/// </summary>
public sealed class SchemaBuilder
{
    // Schema synthesis is a pure function of (entity, key, bagKey) — cacheable globally.
    private static readonly ConcurrentDictionary<(Type, Type, string), JsonObject> SchemaCache = new();

    private readonly IServiceProvider _services;
    private readonly ILogger<SchemaBuilder> _logger;

    public SchemaBuilder(IServiceProvider services, ILogger<SchemaBuilder> logger)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public JsonObject BuildParametersSchema(
        Type entityType,
        Type keyType,
        EntityEndpointDescriptor descriptor,
        EntityEndpointOperationDescriptor operation,
        McpEntityAttribute attribute,
        McpEntityOverride? entityOverride)
        => BuildParametersSchema(entityType, keyType, descriptor, operation, attribute, entityOverride, null, null);

    public JsonObject BuildParametersSchema(
        Type entityType,
        Type keyType,
        EntityEndpointDescriptor descriptor,
        EntityEndpointOperationDescriptor operation,
        McpEntityAttribute attribute,
        McpEntityOverride? entityOverride,
        Type? controllerType,
        EntityOperation? controllerOperation)
    {
        if (entityType is null) throw new ArgumentNullException(nameof(entityType));
        if (keyType is null) throw new ArgumentNullException(nameof(keyType));
        if (descriptor is null) throw new ArgumentNullException(nameof(descriptor));
        if (operation is null) throw new ArgumentNullException(nameof(operation));
        if (attribute is null) throw new ArgumentNullException(nameof(attribute));

        var overrideJson = entityOverride?.SchemaOverride ?? attribute.SchemaOverride;
        if (!string.IsNullOrWhiteSpace(overrideJson))
        {
            try
            {
                var node = JsonNode.Parse(overrideJson);
                if (node is JsonObject obj)
                {
                    return obj;
                }

                _logger.LogWarning("Entity {Entity} supplied schema override that is not a JSON object. Falling back to automatic schema.", entityType.FullName);
            }
            catch (JsonException ex)
            {
                _logger.LogWarning(ex, "Failed to parse schema override for entity {Entity}. Falling back to automatic schema.", entityType.FullName);
            }
        }

        var controllerKey = controllerOperation?.Writes is not null && controllerType is not null
            ? $":{controllerType.AssemblyQualifiedName}"
            : "";
        var bagKey = $"mcp:schema:{operation.Kind}{controllerKey}";
        return GetOrBuild(entityType, keyType, bagKey, () => BuildSchemaInternal(entityType, keyType, descriptor, operation, controllerOperation));
    }

    public JsonObject BuildSemanticSearchSchema()
    {
        var schema = CreateObjectSchema();
        var props = (JsonObject)schema["properties"]!;
        props["query"] = CreateStringProperty("Natural-language semantic search query.");
        props["topK"] = new JsonObject
        {
            ["type"] = "integer",
            ["minimum"] = 1,
            ["maximum"] = 100,
            ["description"] = "Maximum number of similar records to return (default 10, max 100)."
        };
        props["minScore"] = new JsonObject
        {
            ["type"] = "number",
            ["description"] = "Optional minimum similarity score threshold."
        };
        schema["required"] = new JsonArray { "query" };
        return schema;
    }

    public JsonObject BuildSearchSchema()
    {
        var schema = CreateObjectSchema();
        var props = (JsonObject)schema["properties"]!;
        props["query"] = CreateStringProperty("Search query across searchable fields.");
        props["topK"] = new JsonObject
        {
            ["type"] = "integer",
            ["minimum"] = 1,
            ["maximum"] = 100,
            ["description"] = "Maximum number of matching records to return (default 10, max 100)."
        };
        props["minScore"] = new JsonObject
        {
            ["type"] = "number",
            ["description"] = "Optional minimum relevance score threshold."
        };
        props["set"] = CreateStringProperty("Dataset key when routing to a specific tenant or dataset.");
        schema["required"] = new JsonArray { "query" };
        return schema;
    }

    public JsonObject BuildDomainVerbSchema(Type entityType, Type keyType, MethodInfo method)
    {
        if (entityType is null) throw new ArgumentNullException(nameof(entityType));
        if (keyType is null) throw new ArgumentNullException(nameof(keyType));
        if (method is null) throw new ArgumentNullException(nameof(method));

        var bagKey = $"mcp:schema:verb:{method.DeclaringType?.FullName}:{Koan.Core.Reflection.DeclarationOrder.Of(method)}:{method}";
        return GetOrBuild(entityType, keyType, bagKey, () => BuildDomainVerbSchemaInternal(entityType, keyType, method));
    }

    public JsonObject BuildTransitionSchema(
        Type entityType,
        Type keyType,
        string verb,
        EntityEndpointDescriptor descriptor,
        McpEntityAttribute attribute,
        McpEntityOverride? entityOverride)
    {
        if (entityType is null) throw new ArgumentNullException(nameof(entityType));
        if (keyType is null) throw new ArgumentNullException(nameof(keyType));
        if (string.IsNullOrWhiteSpace(verb)) throw new ArgumentException("Verb is required.", nameof(verb));
        if (descriptor is null) throw new ArgumentNullException(nameof(descriptor));
        if (attribute is null) throw new ArgumentNullException(nameof(attribute));

        var overrideJson = entityOverride?.SchemaOverride ?? attribute.SchemaOverride;
        if (!string.IsNullOrWhiteSpace(overrideJson))
        {
            try
            {
                if (JsonNode.Parse(overrideJson) is JsonObject obj)
                {
                    return obj;
                }
            }
            catch (JsonException)
            {
            }
        }

        var bagKey = $"mcp:schema:transition:{verb}";
        return GetOrBuild(entityType, keyType, bagKey, () => BuildTransitionSchemaInternal(entityType, keyType));
    }

    private JsonObject BuildTransitionSchemaInternal(Type entityType, Type keyType)
    {
        var schema = CreateObjectSchema();
        var props = (JsonObject)schema["properties"]!;

        props["id"] = CreateSimpleTypeSchema(keyType, "Entity identifier targeted for state transition.");
        props["set"] = CreateStringProperty("Dataset key when routing to a specific tenant or dataset.");

        var versionType = "string";
        if (EntityShape.TryFor(entityType, out var shape) && shape.VersionToken is { } versionToken)
        {
            versionType = versionToken.PropertyType == typeof(string) ? "string" : "integer";
        }
        props["expectedVersion"] = new JsonObject
        {
            ["type"] = versionType,
            ["description"] = "Optional expected version for optimistic concurrency."
        };
        props[Koan.Mcp.Execution.McpDryRun.ArgumentName] = DryRunProperty();

        foreach (var property in entityType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetGetMethod() is null || property.GetSetMethod(nonPublic: false) is null) continue;
            if (property.GetIndexParameters().Length > 0) continue;
            if (string.Equals(property.Name, "Id", StringComparison.OrdinalIgnoreCase)) continue;
            if (McpFieldPolicy.IsExcludedFromInput(property)) continue;

            var wireName = McpFieldPolicy.ResolveWireName(property);
            if (string.Equals(wireName, "id", StringComparison.OrdinalIgnoreCase)
                || string.Equals(wireName, "set", StringComparison.OrdinalIgnoreCase)
                || string.Equals(wireName, "expectedVersion", StringComparison.OrdinalIgnoreCase)
                || string.Equals(wireName, Koan.Mcp.Execution.McpDryRun.ArgumentName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(wireName, "dryRun", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var propSchema = CreateSchemaForProperty(property, EntityEndpointOperationKind.Transition);
            if (propSchema is null) continue;
            props[wireName] = propSchema;
        }

        schema["required"] = new JsonArray { "id" };
        return schema;
    }

    private JsonObject BuildDomainVerbSchemaInternal(Type entityType, Type keyType, MethodInfo method)
    {
        var schema = CreateObjectSchema();
        var props = (JsonObject)schema["properties"]!;
        var required = new JsonArray();

        props["id"] = keyType == typeof(string)
            ? CreateStringProperty("Identifier of the target entity.")
            : CreateSimpleTypeSchema(keyType, "Identifier of the target entity.")
              ?? CreateStringProperty("Identifier of the target entity.");
        required.Add("id");

        if (EntityShape.TryFor(entityType, out var shape) && shape.VersionToken is { } versionToken)
        {
            props["expectedVersion"] = new JsonObject
            {
                ["type"] = versionToken.PropertyType == typeof(string) ? "string" : "integer",
                ["description"] = "Optional expected version for optimistic concurrency."
            };
        }

        var nullabilityContext = new NullabilityInfoContext();
        foreach (var parameter in method.GetParameters())
        {
            if (parameter.ParameterType == typeof(CancellationToken)) continue;
            if (parameter.IsDefined(typeof(FromServicesAttribute), inherit: true)) continue;
            if (parameter.ParameterType == typeof(IServiceProvider) || parameter.ParameterType == typeof(ClaimsPrincipal)) continue;
            if (string.IsNullOrWhiteSpace(parameter.Name)) continue;

            var paramName = parameter.Name!;
            var paramSchema = BuildDomainVerbParameterSchema(parameter);
            props[paramName] = paramSchema;

            var isNullable = Nullable.GetUnderlyingType(parameter.ParameterType) is not null
                || nullabilityContext.Create(parameter).ReadState == NullabilityState.Nullable;
            if (!parameter.HasDefaultValue && !isNullable)
            {
                required.Add(paramName);
            }
        }

        schema["required"] = required;
        return schema;
    }

    private JsonObject BuildDomainVerbParameterSchema(ParameterInfo parameter)
    {
        var targetType = Nullable.GetUnderlyingType(parameter.ParameterType) ?? parameter.ParameterType;

        JsonObject? paramSchema = null;
        if (targetType.IsEnum)
        {
            paramSchema = new JsonObject
            {
                ["type"] = "string",
                ["enum"] = new JsonArray(targetType.GetEnumNames()
                    .Select(n => (JsonNode)Koan.Mcp.CustomTools.McpCustomToolRegistry.WireName(targetType, n))
                    .ToArray())
            };
        }
        else if (targetType != typeof(object))
        {
            try
            {
                var aiSchema = AiShape.For(targetType).Schema;
                paramSchema = JsonNode.Parse(aiSchema.GetRawText()) as JsonObject;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "AiShape schema export failed for parameter {Parameter} ({Type}); falling back.", parameter.Name, targetType.Name);
            }
        }

        paramSchema ??= CreateSimpleTypeSchema(targetType, null) ?? new JsonObject { ["type"] = "object" };

        var description = parameter.GetCustomAttribute<McpDescriptionAttribute>()?.Description
            ?? parameter.GetCustomAttribute<DescriptionAttribute>()?.Description;
        if (!string.IsNullOrWhiteSpace(description))
        {
            paramSchema["description"] = description.Trim();
        }

        return paramSchema;
    }

    private JsonObject GetOrBuild(Type entityType, Type keyType, string bagKey, Func<JsonObject> factory)
        => SchemaCache.GetOrAdd((entityType, keyType, bagKey), _ => factory());

    private JsonObject BuildSchemaInternal(
        Type entityType,
        Type keyType,
        EntityEndpointDescriptor descriptor,
        EntityEndpointOperationDescriptor operation,
        EntityOperation? controllerOperation)
    {
        return operation.Kind switch
        {
            EntityEndpointOperationKind.Collection => BuildCollectionSchema(descriptor, operation),
            EntityEndpointOperationKind.Query => BuildQuerySchema(descriptor, operation),
            EntityEndpointOperationKind.GetNew => BuildGetNewSchema(),
            EntityEndpointOperationKind.GetById => BuildGetByIdSchema(keyType, operation),
            EntityEndpointOperationKind.Upsert => BuildUpsertSchema(entityType, descriptor, controllerOperation),
            EntityEndpointOperationKind.UpsertMany => BuildUpsertManySchema(entityType, descriptor, controllerOperation),
            EntityEndpointOperationKind.Delete => BuildDeleteSchema(keyType, operation),
            EntityEndpointOperationKind.DeleteMany => BuildDeleteManySchema(keyType, operation),
            EntityEndpointOperationKind.DeleteByQuery => BuildDeleteByQuerySchema(operation),
            EntityEndpointOperationKind.DeleteAll => BuildDeleteAllSchema(operation),
            EntityEndpointOperationKind.Patch => BuildPatchSchema(entityType, keyType, controllerOperation),
            _ => CreateObjectSchema()
        };
    }

    private JsonObject BuildCollectionSchema(EntityEndpointDescriptor descriptor, EntityEndpointOperationDescriptor operation)
    {
        var schema = CreateObjectSchema();
        var props = (JsonObject)schema["properties"]!;
        var metadata = descriptor.Metadata;

        // No `q`: the MCP edge never offers an argument that reaches a provider query (WEB-0074). The structured
        // filter is the one way to narrow a collection, and what the schema describes is what the edge enforces.
        props["filter"] = CreateStringProperty("JSON filter expression compiled into repository predicates.");
        props["ignoreCase"] = CreateBooleanProperty("When true string comparisons ignore case sensitivity.");
        props["page"] = new JsonObject
        {
            ["type"] = "integer",
            ["minimum"] = 1,
            ["description"] = "Page number to request."
        };
        props["pageSize"] = new JsonObject
        {
            ["type"] = "integer",
            ["minimum"] = 1,
            ["maximum"] = metadata.MaxPageSize,
            ["description"] = $"Number of items per page (default {metadata.DefaultPageSize}); a larger value is clamped to the server's maximum."
        };
        props["sort"] = CreateStringProperty("Sort expression using field[:direction] format.");
        props["accept"] = CreateStringProperty("Optional Accept header override (view negotiation).");
        props["forcePagination"] = CreateBooleanProperty("When true pages the result (page 1, default size) without page or pageSize. With none of the three the whole collection is returned, up to the server's safety limit.");
        props["extras"] = new JsonObject
        {
            ["type"] = "object",
            ["description"] = "Additional query parameters forwarded to hooks.",
            ["additionalProperties"] = new JsonObject { ["type"] = "string" }
        };

        if (operation.SupportsDatasetRouting)
        {
            props["set"] = CreateStringProperty("Dataset key when using multitenant routing.");
        }

        if (operation.SupportsShape && metadata.AllowedShapes.Count > 0)
        {
            props["shape"] = new JsonObject
            {
                ["type"] = "string",
                ["description"] = "Response shaping hint.",
                ["enum"] = new JsonArray(metadata.AllowedShapes.Select(s => (JsonNode)s).ToArray())
            };
        }

        if (operation.SupportsRelationships)
        {
            props["with"] = CreateStringProperty("Relationship expansion hints: \"all\" or comma-separated relationship names (e.g. \"customer,orders\").");
        }

        return schema;
    }

    private JsonObject BuildQuerySchema(EntityEndpointDescriptor descriptor, EntityEndpointOperationDescriptor operation)
    {
        var schema = CreateObjectSchema();
        var props = (JsonObject)schema["properties"]!;
        props["filter"] = CreateStringProperty("JSON filter expression used to construct the query.");
        props["ignoreCase"] = CreateBooleanProperty("When true string comparisons ignore case sensitivity.");
        props["accept"] = CreateStringProperty("Optional Accept header override (view negotiation).");
        if (operation.SupportsDatasetRouting)
        {
            props["set"] = CreateStringProperty("Dataset key when routing to a specific tenant or dataset.");
        }
        return schema;
    }

    private static JsonObject BuildGetNewSchema()
    {
        var schema = CreateObjectSchema();
        var props = (JsonObject)schema["properties"]!;
        props["accept"] = CreateStringProperty("Optional Accept header override (view negotiation).");
        return schema;
    }

    private JsonObject BuildGetByIdSchema(Type keyType, EntityEndpointOperationDescriptor operation)
    {
        var schema = CreateObjectSchema();
        var props = (JsonObject)schema["properties"]!;
        props["id"] = CreateSimpleTypeSchema(keyType, "Entity identifier used to load the model.");
        if (operation.SupportsDatasetRouting)
        {
            props["set"] = CreateStringProperty("Dataset key when routing to a specific tenant or dataset.");
        }
        if (operation.SupportsRelationships)
        {
            props["with"] = CreateStringProperty("Relationship expansion hints: \"all\" or comma-separated relationship names (e.g. \"customer,orders\").");
        }
        props["accept"] = CreateStringProperty("Optional Accept header override (view negotiation).");
        schema["required"] = new JsonArray { "id" };
        return schema;
    }

    private JsonObject BuildUpsertSchema(Type entityType, EntityEndpointDescriptor descriptor, EntityOperation? controllerOperation)
    {
        _ = descriptor;
        var schema = CreateObjectSchema();
        var props = (JsonObject)schema["properties"]!;
        props["model"] = BuildEntitySchema(
            entityType,
            "Entity payload to insert or update.",
            EntityEndpointOperationKind.Upsert,
            controllerOperation?.Writes,
            controllerOperation?.WritesRequired);
        props["set"] = CreateStringProperty("Dataset key when routing to a specific tenant or dataset.");
        props["accept"] = CreateStringProperty("Optional Accept header override (view negotiation).");
        props["dry_run"] = DryRunProperty();
        schema["required"] = new JsonArray { "model" };
        return schema;
    }

    private JsonObject BuildUpsertManySchema(Type entityType, EntityEndpointDescriptor descriptor, EntityOperation? controllerOperation)
    {
        _ = descriptor;
        var schema = CreateObjectSchema();
        var props = (JsonObject)schema["properties"]!;
        props["models"] = new JsonObject
        {
            ["type"] = "array",
            ["description"] = "Collection of entity payloads to insert or update.",
            ["items"] = BuildEntitySchema(
                entityType,
                operation: EntityEndpointOperationKind.UpsertMany,
                writes: controllerOperation?.Writes,
                writesRequired: controllerOperation?.WritesRequired)
        };
        props["set"] = CreateStringProperty("Dataset key when routing to a specific tenant or dataset.");
        props["dry_run"] = DryRunProperty();
        schema["required"] = new JsonArray { "models" };
        return schema;
    }

    // AN11 (A1, invariant #14) — every state-mutating verb advertises the reserved dry_run posture so an
    // agent can discover that the mutation is rehearsable without trying it.
    private static JsonObject DryRunProperty()
        => CreateBooleanProperty(Koan.Mcp.Execution.McpDryRun.SchemaDescription);

    private JsonObject BuildDeleteSchema(Type keyType, EntityEndpointOperationDescriptor operation)
    {
        var schema = CreateObjectSchema();
        var props = (JsonObject)schema["properties"]!;
        props["id"] = CreateSimpleTypeSchema(keyType, "Entity identifier targeted for deletion.");
        schema["required"] = new JsonArray { "id" };
        if (operation.SupportsDatasetRouting)
        {
            props["set"] = CreateStringProperty("Dataset key when routing to a specific tenant or dataset.");
        }
        props["dry_run"] = DryRunProperty();
        return schema;
    }

    private JsonObject BuildDeleteManySchema(Type keyType, EntityEndpointOperationDescriptor operation)
    {
        var schema = CreateObjectSchema();
        var props = (JsonObject)schema["properties"]!;
        props["ids"] = new JsonObject
        {
            ["type"] = "array",
            ["description"] = "Identifiers targeted for deletion.",
            ["items"] = CreateSimpleTypeSchema(keyType, null)
        };
        schema["required"] = new JsonArray { "ids" };
        if (operation.SupportsDatasetRouting)
        {
            props["set"] = CreateStringProperty("Dataset key when routing to a specific tenant or dataset.");
        }
        props["dry_run"] = DryRunProperty();
        return schema;
    }

    private JsonObject BuildDeleteByQuerySchema(EntityEndpointOperationDescriptor operation)
    {
        var schema = CreateObjectSchema();
        var props = (JsonObject)schema["properties"]!;
        props["query"] = CreateStringProperty("Query expression used to select records for deletion.");
        schema["required"] = new JsonArray { "query" };
        if (operation.SupportsDatasetRouting)
        {
            props["set"] = CreateStringProperty("Dataset key when routing to a specific tenant or dataset.");
        }
        props["dry_run"] = DryRunProperty();
        return schema;
    }

    private JsonObject BuildDeleteAllSchema(EntityEndpointOperationDescriptor operation)
    {
        var schema = CreateObjectSchema();
        var props = (JsonObject)schema["properties"]!;
        if (operation.SupportsDatasetRouting)
        {
            props["set"] = CreateStringProperty("Dataset key when routing to a specific tenant or dataset.");
        }
        props["dry_run"] = DryRunProperty();
        return schema;
    }

    private JsonObject BuildPatchSchema(Type entityType, Type keyType, EntityOperation? controllerOperation)
    {
        var schema = CreateObjectSchema();
        var props = (JsonObject)schema["properties"]!;
        props["id"] = CreateSimpleTypeSchema(keyType, "Entity identifier targeted for patching.");
        var patchDescription = controllerOperation?.Writes is { } writes
            ? $"JSON Patch operations applied to the entity (allowed fields: {string.Join(", ", writes.Select(EntityOperation.WireName))})."
            : "JSON Patch operations applied to the entity.";
        props["patch"] = new JsonObject
        {
            ["type"] = "array",
            ["description"] = patchDescription,
            ["items"] = new JsonObject
            {
                ["type"] = "object",
                ["required"] = new JsonArray { "op", "path" },
                ["properties"] = new JsonObject
                {
                    ["op"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray { "add", "remove", "replace", "move", "copy", "test" }
                    },
                    ["path"] = CreateStringProperty("JSON Pointer path to the target field."),
                    ["value"] = new JsonObject
                    {
                        ["description"] = "Optional value depending on operation type."
                    },
                    ["from"] = CreateStringProperty("Source path for move/copy operations.")
                },
                ["additionalProperties"] = false
            }
        };
        props["set"] = CreateStringProperty("Dataset key when routing to a specific tenant or dataset.");
        props["accept"] = CreateStringProperty("Optional Accept header override (view negotiation).");
        props["dry_run"] = DryRunProperty();
        schema["required"] = new JsonArray { "id", "patch" };
        return schema;
    }

    private JsonObject BuildEntitySchema(
        Type entityType,
        string? description = null,
        EntityEndpointOperationKind? operation = null,
        IReadOnlyList<PropertyInfo>? writes = null,
        IReadOnlySet<string>? writesRequired = null)
    {
        var schema = CreateObjectSchema().WithDescription(description);
        var props = new JsonObject();
        var required = new JsonArray();
        var allowedWrites = writes is null
            ? null
            : new HashSet<string>(writes.Select(w => w.Name), StringComparer.Ordinal);

        foreach (var property in entityType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetGetMethod() is null) continue;
            if (allowedWrites is not null && !allowedWrites.Contains(property.Name)) continue;
            // [McpIgnore] (input-excluded) drops the property from the upsert/patch input schema and the
            // Code Mode entity interface (which is derived from this schema).
            if (McpFieldPolicy.IsExcludedFromInput(property)) continue;
            var propSchema = CreateSchemaForProperty(property, operation);
            if (propSchema is null) continue;
            // Honor a [JsonPropertyName] rename so the advertised name matches the actual wire name.
            var wireName = McpFieldPolicy.ResolveWireName(property);
            props[wireName] = propSchema;
            if (IsRequired(property) || (writesRequired is not null && writesRequired.Contains(property.Name)))
            {
                required.Add(wireName);
            }
        }

        schema["properties"] = props;
        if (required.Count > 0)
        {
            schema["required"] = required;
        }

        return schema;
    }

    private bool IsRequired(PropertyInfo property)
    {
        var requiredAttribute = property.GetCustomAttribute<RequiredAttribute>();
        return requiredAttribute is not null && !requiredAttribute.AllowEmptyStrings;
    }

    private JsonObject? CreateSchemaForProperty(PropertyInfo property, EntityEndpointOperationKind? operation)
    {
        var schema = CreateSimpleTypeSchema(property.PropertyType, GetPropertyDescription(property, operation));
        if (schema is null)
        {
            _logger.LogDebug("Skipping property {Property} on {Entity} because it cannot be translated to JSON schema.", property.Name, property.DeclaringType?.FullName);
        }
        return schema;
    }

    private static string GetPropertyDescription(PropertyInfo property, EntityEndpointOperationKind? operation)
    {
        foreach (var attribute in property.GetCustomAttributes<McpDescriptionAttribute>())
        {
            if (attribute.Operation == EntityEndpointOperationKind.None)
            {
                return attribute.Description;
            }

            if (operation.HasValue && attribute.Operation == operation.Value)
            {
                return attribute.Description;
            }
        }

        var display = property.GetCustomAttribute<DisplayAttribute>();
        if (!string.IsNullOrWhiteSpace(display?.Description))
        {
            return display.Description;
        }

        var description = property.GetCustomAttribute<DescriptionAttribute>();
        if (!string.IsNullOrWhiteSpace(description?.Description))
        {
            return description.Description;
        }

        return property.Name;
    }

    private JsonObject? CreateSimpleTypeSchema(Type type, string? description)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;

        JsonObject? schema = null;
        if (type == typeof(string) || type == typeof(char))
        {
            schema = new JsonObject { ["type"] = "string" };
        }
        else if (type == typeof(bool))
        {
            schema = new JsonObject { ["type"] = "boolean" };
        }
        else if (type.IsEnum)
        {
            schema = new JsonObject
            {
                ["type"] = "string",
                ["enum"] = new JsonArray(type.GetEnumNames()
                    .Select(n => (JsonNode)Koan.Mcp.CustomTools.McpCustomToolRegistry.WireName(type, n))
                    .ToArray())
            };
        }
        else if (type == typeof(Guid))
        {
            schema = new JsonObject
            {
                ["type"] = "string",
                ["format"] = "uuid"
            };
        }
        else if (type == typeof(DateTime) || type == typeof(DateTimeOffset))
        {
            schema = new JsonObject
            {
                ["type"] = "string",
                ["format"] = "date-time"
            };
        }
        else if (type == typeof(TimeSpan))
        {
            schema = new JsonObject
            {
                ["type"] = "string",
                ["format"] = "duration"
            };
        }
        else if (IsInteger(type))
        {
            schema = new JsonObject { ["type"] = "integer" };
        }
        else if (IsNumber(type))
        {
            schema = new JsonObject { ["type"] = "number" };
        }
        else if (TryGetEnumerableElementType(type, out var elementType))
        {
            schema = new JsonObject
            {
                ["type"] = "array",
                ["items"] = CreateSimpleTypeSchema(elementType, null) ?? new JsonObject()
            };
        }
        else if (type.IsClass && type != typeof(object))
        {
            schema = BuildEntitySchema(type);
        }

        if (schema is not null && !string.IsNullOrWhiteSpace(description))
        {
            schema["description"] = description;
        }

        return schema;
    }

    private static bool TryGetEnumerableElementType(Type type, out Type elementType)
    {
        if (type.IsArray)
        {
            elementType = type.GetElementType() ?? typeof(object);
            return true;
        }

        if (type.IsGenericType)
        {
            if (type.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            {
                elementType = type.GetGenericArguments()[0];
                return true;
            }
        }

        foreach (var iface in type.GetInterfaces())
        {
            if (iface.IsGenericType && iface.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            {
                elementType = iface.GetGenericArguments()[0];
                return true;
            }
        }

        elementType = typeof(object);
        return false;
    }

    private static bool IsInteger(Type type)
    {
        return type == typeof(byte) || type == typeof(sbyte) || type == typeof(short) || type == typeof(ushort) ||
               type == typeof(int) || type == typeof(uint) || type == typeof(long) || type == typeof(ulong);
    }

    private static bool IsNumber(Type type)
    {
        return type == typeof(float) || type == typeof(double) || type == typeof(decimal);
    }

}

