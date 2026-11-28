using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;
using Koan.Web.Attributes;
using Koan.Web.Controllers;
using Koan.Web.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.OpenApi;

namespace Koan.Web.OpenApi.Transformers;

/// <summary>
/// Projects truthful OpenAPI 3.1 operation contracts for Koan <c>Entity*Controller</c> actions,
/// auto-projected <c>Lifecycle.States</c> transitions, and <c>[Command]</c> endpoints (WEB-0093).
/// </summary>
internal sealed class EntityOperationOpenApiTransformer : IOpenApiOperationTransformer
{
    private const string CommandControllerFullName = "Koan.Web.Controllers.CommandEndpointController`2";
    private const string StateTransitionVerbPropertyKey = "Koan.Web.StateTransitionVerb";
    private const string ProblemMediaType = "application/problem+json";

    public async Task TransformAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(context);

        if (context.Description?.ActionDescriptor is not ControllerActionDescriptor descriptor)
        {
            return;
        }

        var controllerType = descriptor.ControllerTypeInfo.AsType();

        if (EntityOperation.EntityOf(controllerType) is { } entityType)
        {
            await TransformEntityOperationAsync(operation, context, descriptor, controllerType, entityType, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (TryGetCommandTypes(controllerType, out var commandType, out var resultType))
        {
            await TransformCommandOperationAsync(operation, context, commandType, resultType, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task TransformEntityOperationAsync(
        OpenApiOperation operation,
        OpenApiOperationTransformerContext context,
        ControllerActionDescriptor descriptor,
        Type controllerType,
        Type entityType,
        CancellationToken cancellationToken)
    {
        var method = descriptor.MethodInfo;
        var entityOp = EntityOperation.Of(method, controllerType);
        var baseMethodName = method.GetBaseDefinition().Name;
        var isTransition = descriptor.Properties.ContainsKey(StateTransitionVerbPropertyKey)
            || string.Equals(baseMethodName, nameof(EntityWriteController<IEntity>.ExecuteStateTransition), StringComparison.Ordinal)
            || descriptor.ActionName.StartsWith("Transition_", StringComparison.Ordinal);

        operation.Parameters ??= new List<IOpenApiParameter>();
        operation.Responses ??= new OpenApiResponses();

        await AddAdmittedQueryParametersAsync(operation.Parameters, entityOp, controllerType, context, cancellationToken).ConfigureAwait(false);

        var entitySchema = await context.GetOrCreateSchemaAsync(entityType, null, cancellationToken).ConfigureAwait(false);
        var problemSchema = await context.GetOrCreateSchemaAsync(typeof(Problem), null, cancellationToken).ConfigureAwait(false);
        var hasVersionToken = EntityShape.TryFor(entityType, out var shape) && shape.VersionToken is not null;

        if (isTransition)
        {
            await TransformStateTransitionAsync(operation, entitySchema, problemSchema, hasVersionToken, cancellationToken).ConfigureAwait(false);
            return;
        }

        switch (baseMethodName)
        {
            case nameof(EntityReadController<IEntity>.GetCollection):
            {
                var summaryType = ResolveSummaryType(controllerType);
                var itemSchema = summaryType is not null
                    ? await context.GetOrCreateSchemaAsync(summaryType, null, cancellationToken).ConfigureAwait(false)
                    : entitySchema;

                OpenApiSchema responseSchema = entityOp.Keyset is not null
                    ? new OpenApiSchema
                    {
                        Type = JsonSchemaType.Object,
                        Required = new HashSet<string>(StringComparer.Ordinal) { "items", "hasMore" },
                        Properties = new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal)
                        {
                            ["items"] = new OpenApiSchema { Type = JsonSchemaType.Array, Items = itemSchema },
                            ["next"] = new OpenApiSchema { Type = JsonSchemaType.String | JsonSchemaType.Null },
                            ["hasMore"] = new OpenApiSchema { Type = JsonSchemaType.Boolean }
                        }
                    }
                    : new OpenApiSchema
                    {
                        Type = JsonSchemaType.Array,
                        Items = itemSchema
                    };

                SetJsonResponse(operation.Responses, StatusCodes.Status200OK, "OK", responseSchema);
                AddProblemResponse(operation.Responses, StatusCodes.Status400BadRequest, "Invalid request parameters or filter.", problemSchema);
                break;
            }

            case nameof(EntityReadController<IEntity>.GetById):
            {
                var ok = SetJsonResponse(operation.Responses, StatusCodes.Status200OK, "OK", entitySchema);
                if (hasVersionToken)
                {
                    AddHeaderIfMissing(ok, "ETag", "Entity version ETag.");
                }
                AddProblemResponse(operation.Responses, StatusCodes.Status400BadRequest, "Invalid request.", problemSchema);
                AddProblemResponse(operation.Responses, StatusCodes.Status404NotFound, "Entity not found.", problemSchema);
                break;
            }

            case nameof(EntityReadController<IEntity>.GetNew):
            {
                var ok = SetJsonResponse(operation.Responses, StatusCodes.Status200OK, "OK", entitySchema);
                if (hasVersionToken)
                {
                    AddHeaderIfMissing(ok, "ETag", "Entity version ETag.");
                }
                AddProblemResponse(operation.Responses, StatusCodes.Status400BadRequest, "Invalid request.", problemSchema);
                break;
            }

            case nameof(EntityReadController<IEntity>.Search):
            {
                var hitArraySchema = new OpenApiSchema
                {
                    Type = JsonSchemaType.Array,
                    Items = new OpenApiSchema
                    {
                        Type = JsonSchemaType.Object,
                        Required = new HashSet<string>(StringComparer.Ordinal) { "item", "score" },
                        Properties = new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal)
                        {
                            ["item"] = entitySchema,
                            ["score"] = new OpenApiSchema { Type = JsonSchemaType.Number, Format = "double" },
                            ["snippet"] = new OpenApiSchema { Type = JsonSchemaType.String }
                        }
                    }
                };
                SetJsonResponse(operation.Responses, StatusCodes.Status200OK, "OK", hitArraySchema);
                AddProblemResponse(operation.Responses, StatusCodes.Status400BadRequest, "Invalid search query.", problemSchema);
                AddProblemResponse(operation.Responses, StatusCodes.Status404NotFound, "Search is not supported on this entity.", problemSchema);
                break;
            }

            case nameof(EntityReadController<IEntity>.Query):
            {
                var queryBodySchema = new OpenApiSchema
                {
                    Type = JsonSchemaType.Object,
                    Properties = new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal)
                    {
                        ["filter"] = new OpenApiSchema { Type = JsonSchemaType.Object, Description = "JSON filter predicate." },
                        ["page"] = new OpenApiSchema { Type = JsonSchemaType.Integer, Minimum = "1" },
                        ["size"] = new OpenApiSchema { Type = JsonSchemaType.Integer, Minimum = "1" },
                        ["set"] = new OpenApiSchema { Type = JsonSchemaType.String, Description = "Partition / dataset name." },
                        ["sort"] = new OpenApiSchema { Type = JsonSchemaType.String, Description = "Sort specification." }
                    }
                };
                await AppendInputMembersToSchemaAsync(queryBodySchema, entityOp, context, isPatch: true, cancellationToken).ConfigureAwait(false);

                operation.RequestBody = new OpenApiRequestBody
                {
                    Required = false,
                    Content = new Dictionary<string, OpenApiMediaType>(StringComparer.OrdinalIgnoreCase)
                    {
                        [KoanWebConstants.ContentTypes.ApplicationJson] = new OpenApiMediaType { Schema = queryBodySchema }
                    }
                };

                SetJsonResponse(operation.Responses, StatusCodes.Status200OK, "OK", new OpenApiSchema
                {
                    Type = JsonSchemaType.Array,
                    Items = entitySchema
                });
                AddProblemResponse(operation.Responses, StatusCodes.Status400BadRequest, "Invalid query payload.", problemSchema);
                break;
            }

            case nameof(EntityWriteController<IEntity>.Upsert):
            {
                var bodySchema = entityOp.Writes is not null
                    ? await BuildRestrictedSchemaAsync(entityOp, context, isPatch: false, cancellationToken).ConfigureAwait(false)
                    : entitySchema;

                operation.RequestBody = new OpenApiRequestBody
                {
                    Required = true,
                    Content = new Dictionary<string, OpenApiMediaType>(StringComparer.OrdinalIgnoreCase)
                    {
                        [KoanWebConstants.ContentTypes.ApplicationJson] = new OpenApiMediaType { Schema = bodySchema }
                    }
                };

                if (entityOp.Declared)
                {
                    operation.Responses.Remove("200");
                    var created = SetJsonResponse(operation.Responses, StatusCodes.Status201Created, "Created", entitySchema);
                    if (hasVersionToken)
                    {
                        AddHeaderIfMissing(created, "ETag", "Entity version ETag.");
                    }
                }
                else
                {
                    var ok = SetJsonResponse(operation.Responses, StatusCodes.Status200OK, "OK", entitySchema);
                    if (hasVersionToken)
                    {
                        AddHeaderIfMissing(ok, "ETag", "Entity version ETag.");
                    }
                }

                AddProblemResponse(operation.Responses, StatusCodes.Status400BadRequest, "Validation or binding failure.", problemSchema);
                AddProblemResponse(operation.Responses, StatusCodes.Status409Conflict, "Conflict (for example duplicate identifier).", problemSchema);
                break;
            }

            case nameof(EntityWriteController<IEntity>.Put):
            {
                var bodySchema = entityOp.Writes is not null
                    ? await BuildRestrictedSchemaAsync(entityOp, context, isPatch: false, cancellationToken).ConfigureAwait(false)
                    : entitySchema;

                operation.RequestBody = new OpenApiRequestBody
                {
                    Required = true,
                    Content = new Dictionary<string, OpenApiMediaType>(StringComparer.OrdinalIgnoreCase)
                    {
                        [KoanWebConstants.ContentTypes.ApplicationJson] = new OpenApiMediaType { Schema = bodySchema }
                    }
                };

                if (hasVersionToken)
                {
                    AddIfMatchHeaderParameter(operation.Parameters);
                }

                var ok = SetJsonResponse(operation.Responses, StatusCodes.Status200OK, "OK", entitySchema);
                if (hasVersionToken)
                {
                    AddHeaderIfMissing(ok, "ETag", "Entity version ETag.");
                }

                AddProblemResponse(operation.Responses, StatusCodes.Status400BadRequest, "Validation or binding failure.", problemSchema);
                AddProblemResponse(operation.Responses, StatusCodes.Status404NotFound, "Entity not found.", problemSchema);
                AddProblemResponse(operation.Responses, StatusCodes.Status409Conflict, "Conflict.", problemSchema);
                if (hasVersionToken)
                {
                    AddProblemResponse(operation.Responses, StatusCodes.Status412PreconditionFailed, "Concurrency precondition failed.", problemSchema);
                }
                break;
            }

            case nameof(EntityWriteController<IEntity>.Patch):
            {
                var partialSchema = entityOp.Writes is not null
                    ? await BuildRestrictedSchemaAsync(entityOp, context, isPatch: true, cancellationToken).ConfigureAwait(false)
                    : entitySchema;

                var jsonPatchSchema = BuildJsonPatch6902Schema();

                operation.RequestBody = new OpenApiRequestBody
                {
                    Required = true,
                    Content = new Dictionary<string, OpenApiMediaType>(StringComparer.OrdinalIgnoreCase)
                    {
                        [KoanWebConstants.ContentTypes.ApplicationJson] = new OpenApiMediaType { Schema = partialSchema },
                        [KoanWebConstants.ContentTypes.ApplicationMergePatch] = new OpenApiMediaType { Schema = partialSchema },
                        [KoanWebConstants.ContentTypes.ApplicationJsonPatch] = new OpenApiMediaType { Schema = jsonPatchSchema }
                    }
                };

                if (hasVersionToken)
                {
                    AddIfMatchHeaderParameter(operation.Parameters);
                }

                var ok = SetJsonResponse(operation.Responses, StatusCodes.Status200OK, "OK", entitySchema);
                if (hasVersionToken)
                {
                    AddHeaderIfMissing(ok, "ETag", "Entity version ETag.");
                }

                AddProblemResponse(operation.Responses, StatusCodes.Status400BadRequest, "Invalid patch payload.", problemSchema);
                AddProblemResponse(operation.Responses, StatusCodes.Status404NotFound, "Entity not found.", problemSchema);
                AddProblemResponse(operation.Responses, StatusCodes.Status409Conflict, "Conflict.", problemSchema);
                if (hasVersionToken)
                {
                    AddProblemResponse(operation.Responses, StatusCodes.Status412PreconditionFailed, "Concurrency precondition failed.", problemSchema);
                }
                break;
            }

            case nameof(EntityWriteController<IEntity>.Delete):
            {
                if (hasVersionToken)
                {
                    AddIfMatchHeaderParameter(operation.Parameters);
                }

                SetJsonResponse(operation.Responses, StatusCodes.Status200OK, "OK", entitySchema);
                AddProblemResponse(operation.Responses, StatusCodes.Status400BadRequest, "Invalid request.", problemSchema);
                AddProblemResponse(operation.Responses, StatusCodes.Status404NotFound, "Entity not found.", problemSchema);
                if (hasVersionToken)
                {
                    AddProblemResponse(operation.Responses, StatusCodes.Status412PreconditionFailed, "Concurrency precondition failed.", problemSchema);
                }
                break;
            }

            case nameof(EntityBulkController<IEntity>.UpsertMany):
            {
                operation.RequestBody = new OpenApiRequestBody
                {
                    Required = true,
                    Content = new Dictionary<string, OpenApiMediaType>(StringComparer.OrdinalIgnoreCase)
                    {
                        [KoanWebConstants.ContentTypes.ApplicationJson] = new OpenApiMediaType
                        {
                            Schema = new OpenApiSchema
                            {
                                Type = JsonSchemaType.Array,
                                Items = entitySchema
                            }
                        }
                    }
                };

                SetJsonResponse(operation.Responses, StatusCodes.Status200OK, "OK", new OpenApiSchema
                {
                    Type = JsonSchemaType.Object,
                    AdditionalPropertiesAllowed = true
                });
                AddProblemResponse(operation.Responses, StatusCodes.Status400BadRequest, "Invalid bulk payload.", problemSchema);
                AddProblemResponse(operation.Responses, StatusCodes.Status409Conflict, "Conflict during bulk write.", problemSchema);
                break;
            }

            case nameof(EntityBulkController<IEntity>.DeleteMany):
            {
                var keyType = shape?.KeyType ?? typeof(string);
                var keySchema = await context.GetOrCreateSchemaAsync(keyType, null, cancellationToken).ConfigureAwait(false);

                operation.RequestBody = new OpenApiRequestBody
                {
                    Required = true,
                    Content = new Dictionary<string, OpenApiMediaType>(StringComparer.OrdinalIgnoreCase)
                    {
                        [KoanWebConstants.ContentTypes.ApplicationJson] = new OpenApiMediaType
                        {
                            Schema = new OpenApiSchema
                            {
                                Type = JsonSchemaType.Array,
                                Items = keySchema
                            }
                        }
                    }
                };

                SetJsonResponse(operation.Responses, StatusCodes.Status200OK, "OK", new OpenApiSchema
                {
                    Type = JsonSchemaType.Object,
                    AdditionalPropertiesAllowed = true
                });
                AddProblemResponse(operation.Responses, StatusCodes.Status400BadRequest, "Invalid identifier list.", problemSchema);
                break;
            }

            case nameof(EntityBulkController<IEntity>.DeleteByQuery):
            case nameof(EntityBulkController<IEntity>.DeleteAll):
            {
                AddProblemResponse(operation.Responses, StatusCodes.Status400BadRequest, "Invalid request.", problemSchema);
                break;
            }
        }
    }

    private static Task TransformStateTransitionAsync(
        OpenApiOperation operation,
        OpenApiSchema entitySchema,
        OpenApiSchema problemSchema,
        bool hasVersionToken,
        CancellationToken cancellationToken)
    {
        _ = cancellationToken;

        operation.RequestBody = new OpenApiRequestBody
        {
            Required = false,
            Content = new Dictionary<string, OpenApiMediaType>(StringComparer.OrdinalIgnoreCase)
            {
                [KoanWebConstants.ContentTypes.ApplicationJson] = new OpenApiMediaType
                {
                    Schema = new OpenApiSchema
                    {
                        Type = JsonSchemaType.Object,
                        AdditionalPropertiesAllowed = true,
                        Description = "Optional state transition payload."
                    }
                }
            }
        };

        if (hasVersionToken)
        {
            AddIfMatchHeaderParameter(operation.Parameters!);
        }

        var ok = SetJsonResponse(operation.Responses!, StatusCodes.Status200OK, "OK", entitySchema);
        if (hasVersionToken)
        {
            AddHeaderIfMissing(ok, "ETag", "Entity version ETag.");
        }

        AddProblemResponse(operation.Responses!, StatusCodes.Status400BadRequest, "Invalid transition request.", problemSchema);
        AddProblemResponse(operation.Responses!, StatusCodes.Status404NotFound, "Entity not found.", problemSchema);
        AddProblemResponse(operation.Responses!, StatusCodes.Status409Conflict, "Invalid state transition or guard refusal.", problemSchema);
        if (hasVersionToken)
        {
            AddProblemResponse(operation.Responses!, StatusCodes.Status412PreconditionFailed, "Concurrency precondition failed.", problemSchema);
        }

        return Task.CompletedTask;
    }

    private static async Task TransformCommandOperationAsync(
        OpenApiOperation operation,
        OpenApiOperationTransformerContext context,
        Type commandType,
        Type resultType,
        CancellationToken cancellationToken)
    {
        var cmdAttr = commandType.GetCustomAttribute<CommandAttribute>(inherit: false);
        var cmdSchema = await context.GetOrCreateSchemaAsync(commandType, null, cancellationToken).ConfigureAwait(false);
        var problemSchema = await context.GetOrCreateSchemaAsync(typeof(Problem), null, cancellationToken).ConfigureAwait(false);

        operation.Parameters ??= new List<IOpenApiParameter>();
        operation.Responses ??= new OpenApiResponses();

        var routeParamNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (cmdAttr is not null && !string.IsNullOrWhiteSpace(cmdAttr.Route))
        {
            var pattern = RoutePatternFactory.Parse(cmdAttr.Route);
            foreach (var routeParam in pattern.Parameters)
            {
                routeParamNames.Add(routeParam.Name);
            }
        }

        var bodySchema = BuildCommandBodySchema(commandType, cmdSchema, routeParamNames);
        if (bodySchema is not null)
        {
            operation.RequestBody = new OpenApiRequestBody
            {
                Required = bodySchema.Required is { Count: > 0 },
                Content = new Dictionary<string, OpenApiMediaType>(StringComparer.OrdinalIgnoreCase)
                {
                    [KoanWebConstants.ContentTypes.ApplicationJson] = new OpenApiMediaType { Schema = bodySchema }
                }
            };
        }

        AddOrUpdateHeaderParameter(
            operation.Parameters,
            "Idempotency-Key",
            required: false,
            new OpenApiSchema { Type = JsonSchemaType.String },
            "Optional idempotency key for deterministic command replay.");

        var successStatus = cmdAttr?.SuccessStatusCode ?? StatusCodes.Status200OK;
        var successKey = successStatus.ToString(CultureInfo.InvariantCulture);

        if (successStatus == StatusCodes.Status204NoContent)
        {
            operation.Responses.Remove("200");
            operation.Responses[successKey] = new OpenApiResponse { Description = "No Content" };
        }
        else
        {
            var resultSchema = await context.GetOrCreateSchemaAsync(resultType, null, cancellationToken).ConfigureAwait(false);
            if (successStatus != StatusCodes.Status200OK)
            {
                operation.Responses.Remove("200");
            }
            SetJsonResponse(operation.Responses, successStatus, "Success", resultSchema);
        }

        AddProblemResponse(operation.Responses, StatusCodes.Status400BadRequest, "Command validation or binding failure.", problemSchema);
        AddProblemResponse(operation.Responses, StatusCodes.Status409Conflict, "Command conflict or idempotency collision.", problemSchema);
    }

    private static OpenApiSchema? BuildCommandBodySchema(
        Type commandType,
        OpenApiSchema cmdSchema,
        HashSet<string> routeParamNames)
    {
        if (routeParamNames.Count == 0)
        {
            return cmdSchema;
        }

        if (cmdSchema.Properties is null)
        {
            return cmdSchema;
        }

        // Map route parameter CLR names to their STJ wire names too, in case [JsonPropertyName] differs.
        var excludedWireNames = new HashSet<string>(routeParamNames, StringComparer.OrdinalIgnoreCase);
        foreach (var prop in commandType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (routeParamNames.Contains(prop.Name))
            {
                var wireName = prop.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name
                    ?? char.ToLowerInvariant(prop.Name[0]) + prop.Name[1..];
                excludedWireNames.Add(wireName);
            }
        }

        var remainingProps = new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal);
        foreach (var kv in cmdSchema.Properties)
        {
            if (!excludedWireNames.Contains(kv.Key))
            {
                remainingProps[kv.Key] = kv.Value;
            }
        }

        if (remainingProps.Count == 0)
        {
            return null;
        }

        var remainingRequired = new HashSet<string>(StringComparer.Ordinal);
        if (cmdSchema.Required is not null)
        {
            foreach (var req in cmdSchema.Required)
            {
                if (!excludedWireNames.Contains(req))
                {
                    remainingRequired.Add(req);
                }
            }
        }

        return new OpenApiSchema
        {
            Type = JsonSchemaType.Object,
            Description = cmdSchema.Description,
            AdditionalPropertiesAllowed = cmdSchema.AdditionalPropertiesAllowed,
            Properties = remainingProps,
            Required = remainingRequired
        };
    }

    private static async Task AddAdmittedQueryParametersAsync(
        IList<IOpenApiParameter> parameters,
        EntityOperation entityOp,
        Type controllerType,
        OpenApiOperationTransformerContext context,
        CancellationToken cancellationToken)
    {
        if (entityOp.Partitions is { } partitions)
        {
            var setSchema = new OpenApiSchema { Type = JsonSchemaType.String };
            if (!partitions.Any && partitions.Names.Count > 0)
            {
                setSchema.Enum = partitions.Names
                    .Select(static name => (JsonNode)JsonValue.Create(name)!)
                    .ToList();
            }

            AddOrUpdateQueryParameter(
                parameters,
                KoanWebConstants.Query.Set,
                setSchema,
                "Target partition / dataset name.");
        }

        if (entityOp.SupportsView)
        {
            var viewDescription = ResolveSummaryType(controllerType) is not null
                ? "Collection projection view (defaults to 'summary'; pass 'full' for full entities)."
                : "Collection projection view.";
            AddOrUpdateQueryParameter(
                parameters,
                "view",
                new OpenApiSchema { Type = JsonSchemaType.String },
                viewDescription);
        }

        if (entityOp.SupportsWith)
        {
            AddOrUpdateQueryParameter(
                parameters,
                "with",
                new OpenApiSchema { Type = JsonSchemaType.String },
                "Relationship expansion hints ('all' or comma-separated relationship names).");
        }

        foreach (var inputMember in entityOp.InputMembers)
        {
            var wireName = EntityOperation.WireName(inputMember);
            var memberSchema = await context.GetOrCreateSchemaAsync(inputMember.PropertyType, null, cancellationToken).ConfigureAwait(false);
            AddOrUpdateQueryParameter(
                parameters,
                wireName,
                memberSchema,
                $"Operation input member '{wireName}'.");
        }
    }

    private static async Task<OpenApiSchema> BuildRestrictedSchemaAsync(
        EntityOperation entityOp,
        OpenApiOperationTransformerContext context,
        bool isPatch,
        CancellationToken cancellationToken)
    {
        var schema = new OpenApiSchema
        {
            Type = JsonSchemaType.Object,
            AdditionalPropertiesAllowed = false,
            Properties = new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal),
            Required = new HashSet<string>(StringComparer.Ordinal)
        };

        if (entityOp.Writes is { } writes)
        {
            foreach (var prop in writes)
            {
                var policy = FieldPolicy.Resolve(prop);
                if (prop.IsDefined(typeof(IgnoreStorageAttribute), inherit: true)
                    || prop.IsDefined(typeof(NotMappedAttribute), inherit: true)
                    || (policy.IsPrivileged && policy.Wire == WirePolicy.Redact))
                {
                    continue;
                }

                var propSchema = await context.GetOrCreateSchemaAsync(prop.PropertyType, null, cancellationToken).ConfigureAwait(false);
                if (policy.IsPrivileged && policy.Wire == WirePolicy.WriteOnly)
                {
                    propSchema.WriteOnly = true;
                    if ((Nullable.GetUnderlyingType(prop.PropertyType) ?? prop.PropertyType) == typeof(string))
                    {
                        propSchema.Format = "password";
                    }
                }
                if (prop.IsDefined(typeof(Koan.Data.Abstractions.Annotations.TimestampAttribute), inherit: true))
                {
                    propSchema.ReadOnly = true;
                }

                var wireName = EntityOperation.WireName(prop);
                schema.Properties[wireName] = propSchema;

                if (!isPatch && (entityOp.WritesRequired.Contains(prop.Name) || IsRequiredMember(prop)))
                {
                    schema.Required.Add(wireName);
                }
            }
        }

        await AppendInputMembersToSchemaAsync(schema, entityOp, context, isPatch, cancellationToken).ConfigureAwait(false);
        return schema;
    }

    private static async Task AppendInputMembersToSchemaAsync(
        OpenApiSchema schema,
        EntityOperation entityOp,
        OpenApiOperationTransformerContext context,
        bool isPatch,
        CancellationToken cancellationToken)
    {
        if (entityOp.InputMembers.Count == 0)
        {
            return;
        }

        schema.Properties ??= new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal);
        schema.Required ??= new HashSet<string>(StringComparer.Ordinal);

        foreach (var inputMember in entityOp.InputMembers)
        {
            var wireName = EntityOperation.WireName(inputMember);
            var memberSchema = await context.GetOrCreateSchemaAsync(inputMember.PropertyType, null, cancellationToken).ConfigureAwait(false);
            schema.Properties[wireName] = memberSchema;

            if (!isPatch && IsRequiredMember(inputMember))
            {
                schema.Required.Add(wireName);
            }
        }
    }

    private static OpenApiSchema BuildJsonPatch6902Schema()
        => new()
        {
            Type = JsonSchemaType.Array,
            Description = "RFC 6902 JSON Patch operations.",
            Items = new OpenApiSchema
            {
                Type = JsonSchemaType.Object,
                AdditionalPropertiesAllowed = false,
                Required = new HashSet<string>(StringComparer.Ordinal) { "op", "path" },
                Properties = new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal)
                {
                    ["op"] = new OpenApiSchema
                    {
                        Type = JsonSchemaType.String,
                        Enum =
                        [
                            JsonValue.Create("add")!,
                            JsonValue.Create("remove")!,
                            JsonValue.Create("replace")!,
                            JsonValue.Create("move")!,
                            JsonValue.Create("copy")!,
                            JsonValue.Create("test")!
                        ]
                    },
                    ["path"] = new OpenApiSchema { Type = JsonSchemaType.String, Description = "Target JSON Pointer path." },
                    ["from"] = new OpenApiSchema { Type = JsonSchemaType.String, Description = "Source JSON Pointer path for move/copy." },
                    ["value"] = new OpenApiSchema { Description = "Value for add, replace, or test operations." }
                }
            }
        };

    private static bool TryGetCommandTypes(Type controllerType, out Type commandType, out Type resultType)
    {
        if (controllerType.IsGenericType
            && string.Equals(controllerType.GetGenericTypeDefinition().FullName, CommandControllerFullName, StringComparison.Ordinal))
        {
            var args = controllerType.GetGenericArguments();
            if (args.Length == 2)
            {
                commandType = args[0];
                resultType = args[1];
                return true;
            }
        }

        commandType = null!;
        resultType = null!;
        return false;
    }

    private static Type? ResolveSummaryType(Type controllerType)
    {
        for (var current = controllerType; current is not null; current = current.BaseType)
        {
            if (current.IsGenericType && current.GetGenericTypeDefinition() == typeof(EntitySummaryController<,>))
            {
                return current.GetGenericArguments()[1];
            }
        }

        return null;
    }

    private static bool IsRequiredMember(PropertyInfo prop)
        => prop.GetCustomAttribute<RequiredAttribute>(inherit: true) is { AllowEmptyStrings: false };

    private static OpenApiResponse SetJsonResponse(OpenApiResponses responses, int statusCode, string description, IOpenApiSchema schema)
    {
        var key = statusCode.ToString(CultureInfo.InvariantCulture);
        if (!responses.TryGetValue(key, out var existing) || existing is not OpenApiResponse response)
        {
            response = new OpenApiResponse { Description = description };
            responses[key] = response;
        }
        else if (string.IsNullOrWhiteSpace(response.Description))
        {
            response.Description = description;
        }

        response.Content ??= new Dictionary<string, OpenApiMediaType>(StringComparer.OrdinalIgnoreCase);
        response.Content[KoanWebConstants.ContentTypes.ApplicationJson] = new OpenApiMediaType
        {
            Schema = schema
        };
        return response;
    }

    private static void AddProblemResponse(OpenApiResponses responses, int statusCode, string description, IOpenApiSchema problemSchema)
    {
        var key = statusCode.ToString(CultureInfo.InvariantCulture);
        if (!responses.TryGetValue(key, out var existing) || existing is not OpenApiResponse response)
        {
            response = new OpenApiResponse { Description = description };
            responses[key] = response;
        }
        else if (string.IsNullOrWhiteSpace(response.Description))
        {
            response.Description = description;
        }

        response.Content ??= new Dictionary<string, OpenApiMediaType>(StringComparer.OrdinalIgnoreCase);
        response.Content[ProblemMediaType] = new OpenApiMediaType
        {
            Schema = problemSchema
        };
    }

    private static void AddIfMatchHeaderParameter(IList<IOpenApiParameter> parameters)
        => AddOrUpdateHeaderParameter(
            parameters,
            "If-Match",
            required: false,
            new OpenApiSchema { Type = JsonSchemaType.String },
            "Optimistic concurrency ETag precondition.");

    private static void AddOrUpdateQueryParameter(IList<IOpenApiParameter> parameters, string name, OpenApiSchema schema, string description)
        => AddOrUpdateParameter(parameters, name, ParameterLocation.Query, required: false, schema, description);

    private static void AddOrUpdateHeaderParameter(IList<IOpenApiParameter> parameters, string name, bool required, OpenApiSchema schema, string description)
        => AddOrUpdateParameter(parameters, name, ParameterLocation.Header, required, schema, description);

    private static void AddOrUpdateParameter(
        IList<IOpenApiParameter> parameters,
        string name,
        ParameterLocation location,
        bool required,
        OpenApiSchema schema,
        string description)
    {
        var existing = parameters.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase) && p.In == location);
        if (existing is OpenApiParameter mutable)
        {
            mutable.Schema = schema;
            mutable.Description = description;
            mutable.Required = required;
            return;
        }

        if (existing is not null)
        {
            parameters.Remove(existing);
        }

        parameters.Add(new OpenApiParameter
        {
            Name = name,
            In = location,
            Required = required,
            Schema = schema,
            Description = description
        });
    }

    private static void AddHeaderIfMissing(OpenApiResponse response, string name, string description)
    {
        response.Headers ??= new Dictionary<string, IOpenApiHeader>(StringComparer.OrdinalIgnoreCase);
        if (response.Headers.ContainsKey(name))
        {
            return;
        }

        response.Headers[name] = new OpenApiHeader
        {
            Description = description,
            Schema = new OpenApiSchema { Type = JsonSchemaType.String }
        };
    }
}
