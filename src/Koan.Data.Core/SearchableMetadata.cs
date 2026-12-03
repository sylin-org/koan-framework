using System.ComponentModel.DataAnnotations.Schema;
using System.Reflection;
using System.Runtime.CompilerServices;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;

namespace Koan.Data.Core;

public sealed record SearchableFieldSpec(
    PropertyInfo Property,
    double Weight,
    bool CaseSensitive,
    string? Language);

public sealed record SearchableSpec(
    IReadOnlyList<SearchableFieldSpec> Fields,
    string Language,
    bool HasExplicitAttribute)
{
    public const string DefaultLanguage = LexicalSpec.DefaultLanguage;

    public IReadOnlyList<PropertyInfo> Properties { get; } = Fields.Select(static field => field.Property).ToArray();

    public IReadOnlyList<string> FieldNames { get; } = Fields.Select(static field => field.Property.Name).ToArray();
}

/// <summary>
/// Reads an entity's <c>[Searchable]</c> (and fallback <c>[Embed]</c>/<c>[Embedding]</c>) declaration once per type.
/// </summary>
public static class SearchableMetadata
{
    private const string EmbeddingAttributeFullName = "Koan.Data.AI.Attributes.EmbeddingAttribute";
    private const string EmbedAttributeFullName = "Koan.Data.AI.Attributes.EmbedAttribute";
    private const string EmbeddingIgnoreAttributeFullName = "Koan.Data.AI.Attributes.EmbeddingIgnoreAttribute";

    private static readonly ConditionalWeakTable<Type, Declaration> Cache = new();
    private static readonly ConditionalWeakTable<Type, IReadOnlyList<SearchableFieldSpec>> PortableFallbackCache = new();

    public static SearchableSpec? Get(Type entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        return Cache.GetValue(entityType, static type => new Declaration(Compile(type))).Spec;
    }

    public static bool HasExplicitSearchable(Type entityType)
        => Get(entityType)?.HasExplicitAttribute == true;

    internal static IReadOnlyList<SearchableFieldSpec> GetPortableFallbackFields(Type entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        return PortableFallbackCache.GetValue(entityType, static type =>
        {
            var idProp = (Model.EntityDescriptor.TryFor(type, out var descriptor) ? descriptor.Identity.Property : null);
            var fields = new List<SearchableFieldSpec>();
            foreach (var property in type.GetProperties(BindingFlags.Instance | BindingFlags.Public))
            {
                if (!IsAutoDiscoverableTextProperty(property, idProp)) continue;
                fields.Add(new SearchableFieldSpec(property, 1.0, CaseSensitive: false, Language: null));
            }
            return fields.AsReadOnly();
        });
    }

    private static SearchableSpec? Compile(Type entityType)
    {
        var classAttr = entityType.GetCustomAttribute<SearchableAttribute>(inherit: true);
        var properties = entityType.GetProperties(BindingFlags.Instance | BindingFlags.Public);
        var idProp = (Model.EntityDescriptor.TryFor(entityType, out var descriptor) ? descriptor.Identity.Property : null);

        var fields = new List<SearchableFieldSpec>();
        string? language = null;

        if (classAttr is not null && !string.IsNullOrWhiteSpace(classAttr.Language))
        {
            language = ValidateLanguage(entityType, propertyName: null, classAttr.Language);
        }

        if (classAttr is not null)
        {
            ValidateWeight(entityType, propertyName: null, classAttr.Weight);

            foreach (var property in properties)
            {
                if (property.GetIndexParameters().Length > 0) continue;
                var propAttr = property.GetCustomAttribute<SearchableAttribute>(inherit: true);
                if (propAttr is not null)
                {
                    ValidateExplicitSearchableProperty(entityType, property, propAttr, ref language);
                    var effectiveWeight = propAttr.Weight;
                    var effectiveCase = propAttr.CaseSensitive || classAttr.CaseSensitive;
                    fields.Add(new SearchableFieldSpec(property, effectiveWeight, effectiveCase, propAttr.Language ?? classAttr.Language));
                    continue;
                }

                if (!IsAutoDiscoverableTextProperty(property, idProp)) continue;
                fields.Add(new SearchableFieldSpec(property, classAttr.Weight, classAttr.CaseSensitive, classAttr.Language));
            }

            return fields.Count == 0
                ? null
                : new SearchableSpec(fields.AsReadOnly(), language ?? SearchableSpec.DefaultLanguage, HasExplicitAttribute: true);
        }

        foreach (var property in properties)
        {
            if (property.GetIndexParameters().Length > 0) continue;
            var propAttr = property.GetCustomAttribute<SearchableAttribute>(inherit: true);
            if (propAttr is null) continue;
            ValidateExplicitSearchableProperty(entityType, property, propAttr, ref language);
            fields.Add(new SearchableFieldSpec(property, propAttr.Weight, propAttr.CaseSensitive, propAttr.Language));
        }

        if (fields.Count > 0)
            return new SearchableSpec(fields.AsReadOnly(), language ?? SearchableSpec.DefaultLanguage, HasExplicitAttribute: true);

        if (HasEmbeddingAttribute(entityType))
        {
            foreach (var property in properties)
            {
                if (!IsAutoDiscoverableTextProperty(property, idProp)) continue;
                fields.Add(new SearchableFieldSpec(property, 1.0, CaseSensitive: false, Language: null));
            }

            return fields.Count == 0
                ? null
                : new SearchableSpec(fields.AsReadOnly(), SearchableSpec.DefaultLanguage, HasExplicitAttribute: false);
        }

        return null;
    }

    private static void ValidateExplicitSearchableProperty(
        Type entityType,
        PropertyInfo property,
        SearchableAttribute attribute,
        ref string? language)
    {
        if (property.IsDefined(typeof(ClassifiedAttribute), inherit: true))
            throw new InvalidOperationException(
                $"[Searchable] on {entityType.Name}.{property.Name} is not supported because the property is marked [Classified]. " +
                "Classified fields are encrypted at rest and cannot be indexed for plaintext search; remove [Searchable] from the classified property.");
        if (property.IsDefined(typeof(IgnoreStorageAttribute), inherit: true) ||
            property.IsDefined(typeof(NotMappedAttribute), inherit: true))
            throw new InvalidOperationException(
                $"[Searchable] on {entityType.Name}.{property.Name} is not supported because the property is marked [IgnoreStorage] or [NotMapped]. " +
                "Unpersisted properties cannot participate in search indexing; remove [Searchable] or persist the property.");
        if (property.PropertyType != typeof(string))
            throw new InvalidOperationException(
                $"[Searchable] on {entityType.Name}.{property.Name} requires a string property; " +
                $"{property.PropertyType.Name} cannot be tokenized.");
        if (property.GetMethod is null)
            throw new InvalidOperationException($"[Searchable] on {entityType.Name}.{property.Name} requires a readable property.");

        ValidateWeight(entityType, property.Name, attribute.Weight);

        if (!string.IsNullOrWhiteSpace(attribute.Language))
        {
            var declared = ValidateLanguage(entityType, property.Name, attribute.Language);
            if (language is not null && !string.Equals(language, declared, StringComparison.Ordinal))
                throw new InvalidOperationException(
                    $"{entityType.Name} declares two search languages ('{language}' and '{declared}'); one entity tokenizes by one language.");
            language = declared;
        }
    }

    private static void ValidateWeight(Type entityType, string? propertyName, double weight)
    {
        if (double.IsNaN(weight) || double.IsInfinity(weight) || weight <= 0)
        {
            var target = propertyName is null ? entityType.Name : $"{entityType.Name}.{propertyName}";
            throw new InvalidOperationException($"[Searchable(Weight = {weight})] on {target} requires a positive finite weight.");
        }
    }

    private static string ValidateLanguage(Type entityType, string? propertyName, string rawLanguage)
    {
        var declared = rawLanguage.Trim().ToLowerInvariant();
        if (!LexicalMetadata.IsLanguageName(declared))
        {
            var target = propertyName is null ? entityType.Name : $"{entityType.Name}.{propertyName}";
            throw new InvalidOperationException(
                $"[Searchable(Language = \"{rawLanguage}\")] on {target} is not a text search " +
                "configuration name: use lower-case letters and underscores, such as \"english\" or \"simple\".");
        }
        return declared;
    }

    private static bool IsAutoDiscoverableTextProperty(PropertyInfo property, PropertyInfo? idProp)
    {
        if (property.GetIndexParameters().Length > 0) return false;
        if (property.PropertyType != typeof(string) || property.GetMethod is null) return false;
        if (idProp is not null && property == idProp) return false;
        if (property.IsDefined(typeof(IdentifierAttribute), inherit: true)) return false;
        if (string.Equals(property.Name, "Id", StringComparison.Ordinal)) return false;
        if (property.IsDefined(typeof(PrivilegedAttribute), inherit: true)) return false;
        if (property.IsDefined(typeof(IgnoreStorageAttribute), inherit: true) ||
            property.IsDefined(typeof(NotMappedAttribute), inherit: true)) return false;
        if (HasAttributeByFullName(property, EmbeddingIgnoreAttributeFullName)) return false;
        return true;
    }

    private static bool HasEmbeddingAttribute(Type entityType)
    {
        foreach (var attr in entityType.GetCustomAttributes(inherit: true))
        {
            for (var current = attr.GetType(); current is not null && current != typeof(Attribute); current = current.BaseType)
            {
                if (string.Equals(current.FullName, EmbeddingAttributeFullName, StringComparison.Ordinal) ||
                    string.Equals(current.FullName, EmbedAttributeFullName, StringComparison.Ordinal))
                    return true;
            }
        }
        return false;
    }

    private static bool HasAttributeByFullName(MemberInfo member, string fullName)
    {
        foreach (var attr in member.GetCustomAttributes(inherit: true))
        {
            for (var current = attr.GetType(); current is not null && current != typeof(Attribute); current = current.BaseType)
            {
                if (string.Equals(current.FullName, fullName, StringComparison.Ordinal))
                    return true;
            }
        }
        return false;
    }

    private sealed record Declaration(SearchableSpec? Spec);
}
