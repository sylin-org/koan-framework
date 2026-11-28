using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations.Schema;
using System.Linq;
using System.Reflection;
using System.Text.Json.Serialization.Metadata;
using System.Threading;
using System.Threading.Tasks;
using Koan.Data.Abstractions.Annotations;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Koan.Web.OpenApi.Transformers;

/// <summary>
/// Projects Koan entity wire truths onto generated OpenAPI 3.1 schemas (WEB-0093):
/// omits <c>[IgnoreStorage]</c>, <c>[NotMapped]</c>, and <see cref="WirePolicy.Redact"/> fields;
/// marks <see cref="WirePolicy.WriteOnly"/> (<c>[Secret]</c>) as <c>writeOnly: true</c> (and <c>format: "password"</c>);
/// marks <c>[Timestamp]</c> and derived <c>BlobRef</c>/<c>MediaRef</c> metadata as <c>readOnly: true</c>;
/// and populates <see cref="OpenApiDiscriminator"/> for polymorphic entity families.
/// </summary>
internal sealed class EntitySchemaTransformer : IOpenApiSchemaTransformer
{
    private static readonly string[] ReadOnlyMediaProperties =
    [
        "size",
        "contentHash",
        "provider",
        "width",
        "height"
    ];

    public async Task TransformAsync(OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(context);

        if (context.JsonPropertyInfo is { } jsonProp)
        {
            ApplyPropertyConstraints(schema, jsonProp);
            return;
        }

        var typeInfo = context.JsonTypeInfo;
        if (typeInfo is null || typeInfo.Kind != JsonTypeInfoKind.Object)
        {
            return;
        }

        if (schema.Properties is not null)
        {
            ApplyObjectPropertyRules(schema, typeInfo);
        }

        if (typeInfo.PolymorphismOptions is { } poly
            && !string.IsNullOrWhiteSpace(poly.TypeDiscriminatorPropertyName)
            && poly.DerivedTypes.Count > 0)
        {
            await ApplyPolymorphismAsync(schema, typeInfo, poly, context, cancellationToken).ConfigureAwait(false);
        }
    }

    private static void ApplyPropertyConstraints(OpenApiSchema schema, JsonPropertyInfo jsonProp)
    {
        if (jsonProp.AttributeProvider is MemberInfo member)
        {
            var policy = FieldPolicy.Resolve(member);
            if (policy.IsPrivileged && policy.Wire == WirePolicy.WriteOnly)
            {
                schema.WriteOnly = true;
                if (IsStringType(jsonProp.PropertyType))
                {
                    schema.Format = "password";
                }
            }

            if (member.IsDefined(typeof(TimestampAttribute), inherit: true))
            {
                schema.ReadOnly = true;
            }
        }

        if (IsBlobOrMediaRef(jsonProp.DeclaringType) && IsReadOnlyMediaProperty(jsonProp.Name))
        {
            schema.ReadOnly = true;
        }
    }

    private static void ApplyObjectPropertyRules(OpenApiSchema schema, JsonTypeInfo typeInfo)
    {
        var properties = schema.Properties!;

        foreach (var prop in typeInfo.Properties)
        {
            if (prop.IsExtensionData || prop.AttributeProvider is not MemberInfo member)
            {
                continue;
            }

            var policy = FieldPolicy.Resolve(member);
            var isExcluded = member.IsDefined(typeof(IgnoreStorageAttribute), inherit: true)
                || member.IsDefined(typeof(NotMappedAttribute), inherit: true)
                || (policy.IsPrivileged && policy.Wire == WirePolicy.Redact);

            var key = FindPropertyKey(properties, prop.Name);
            if (isExcluded)
            {
                if (key is not null)
                {
                    properties.Remove(key);
                    schema.Required?.Remove(key);
                }
                continue;
            }

            if (key is not null && properties[key] is OpenApiSchema mutableProp)
            {
                if (policy.IsPrivileged && policy.Wire == WirePolicy.WriteOnly)
                {
                    mutableProp.WriteOnly = true;
                    if (IsStringType(prop.PropertyType))
                    {
                        mutableProp.Format = "password";
                    }
                }

                if (member.IsDefined(typeof(TimestampAttribute), inherit: true))
                {
                    mutableProp.ReadOnly = true;
                }
            }
        }

        if (IsBlobOrMediaRef(typeInfo.Type))
        {
            foreach (var key in properties.Keys.ToArray())
            {
                if (IsReadOnlyMediaProperty(key) && properties[key] is OpenApiSchema mutableProp)
                {
                    mutableProp.ReadOnly = true;
                }
            }
        }
    }

    private static async Task ApplyPolymorphismAsync(
        OpenApiSchema schema,
        JsonTypeInfo typeInfo,
        JsonPolymorphismOptions poly,
        OpenApiSchemaTransformerContext context,
        CancellationToken cancellationToken)
    {
        schema.Discriminator ??= new OpenApiDiscriminator();
        schema.Discriminator.PropertyName = poly.TypeDiscriminatorPropertyName;
        schema.Discriminator.Mapping ??= new Dictionary<string, OpenApiSchemaReference>(StringComparer.Ordinal);

        foreach (var derived in poly.DerivedTypes)
        {
            if (derived.TypeDiscriminator is not string discriminator || string.IsNullOrWhiteSpace(discriminator))
            {
                continue;
            }

            if (derived.DerivedType == typeInfo.Type)
            {
                var selfId = ResolveSchemaId(schema, typeInfo.Type);
                EnsureComponentSchema(context.Document, selfId, schema);
                schema.Discriminator.Mapping[discriminator] = new OpenApiSchemaReference(selfId, context.Document);
            }
            else
            {
                var derivedSchema = await context.GetOrCreateSchemaAsync(derived.DerivedType, null, cancellationToken).ConfigureAwait(false);
                var derivedId = ResolveSchemaId(derivedSchema, derived.DerivedType);
                EnsureComponentSchema(context.Document, derivedId, derivedSchema);
                schema.Discriminator.Mapping[discriminator] = new OpenApiSchemaReference(derivedId, context.Document);
            }
        }
    }

    private static string? FindPropertyKey(IDictionary<string, IOpenApiSchema> properties, string wireName)
    {
        if (properties.ContainsKey(wireName))
        {
            return wireName;
        }

        foreach (var key in properties.Keys)
        {
            if (string.Equals(key, wireName, StringComparison.OrdinalIgnoreCase))
            {
                return key;
            }
        }

        return null;
    }

    private static string ResolveSchemaId(OpenApiSchema schema, Type type)
    {
        if (schema.Metadata is not null
            && schema.Metadata.TryGetValue("x-schema-id", out var idObj)
            && idObj is string id
            && !string.IsNullOrWhiteSpace(id))
        {
            return id;
        }

        return type.Name;
    }

    private static void EnsureComponentSchema(OpenApiDocument? document, string schemaId, OpenApiSchema schema)
    {
        if (document is null || string.IsNullOrWhiteSpace(schemaId))
        {
            return;
        }

        document.Components ??= new OpenApiComponents();
        document.Components.Schemas ??= new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal);
        if (!document.Components.Schemas.ContainsKey(schemaId))
        {
            document.Components.Schemas[schemaId] = schema;
        }
    }

    private static bool IsStringType(Type type)
        => (Nullable.GetUnderlyingType(type) ?? type) == typeof(string);

    private static bool IsBlobOrMediaRef(Type? type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.FullName is "Koan.Storage.Model.BlobRef" or "Koan.Media.MediaRef")
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsReadOnlyMediaProperty(string name)
        => ReadOnlyMediaProperties.Contains(name, StringComparer.OrdinalIgnoreCase);
}
