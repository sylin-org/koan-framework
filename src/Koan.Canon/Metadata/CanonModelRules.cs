using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Diagnostics.CodeAnalysis;
using Koan.Canon;
using Koan.Core.Reflection;

namespace Koan.Canon;

/// <summary>
/// Describes reconcile behavior declared on a canonical model via attributes.
/// </summary>
public sealed class CanonModelRules
{
    private static readonly ConcurrentDictionary<Type, CanonModelRules> Cache = new();

    private CanonModelRules(
        Type modelType,
        IReadOnlyList<PropertyInfo> keyProperties,
        IReadOnlyDictionary<PropertyInfo, ReconcileRule> policyByProperty,
        IReadOnlyDictionary<string, Keep> ruleByName,
        IReadOnlyDictionary<string, ReconcileRule> ruleDescriptorsByName,
        bool auditEnabled,
        bool holdOnUnion)
    {
        ModelType = modelType;
        KeyProperties = keyProperties;
        RulesByProperty = policyByProperty;
        PolicyByName = ruleByName;
        PolicyDescriptorsByName = ruleDescriptorsByName;
        MatchKeyNames = keyProperties.Select(static property => property.Name).ToArray();
        AuditEnabled = auditEnabled;
        HoldOnUnion = holdOnUnion;
    }

    /// <summary>
    /// Canonical model CLR type.
    /// </summary>
    public Type ModelType { get; }

    /// <summary>
    /// Properties that compose the match key, in declaration order.
    /// </summary>
    public IReadOnlyList<PropertyInfo> KeyProperties { get; }

    /// <summary>
    /// Property name list for serialization and diagnostics.
    /// </summary>
    public IReadOnlyList<string> MatchKeyNames { get; }

    /// <summary>
    /// Policies keyed by reflected property metadata.
    /// </summary>
    public IReadOnlyDictionary<PropertyInfo, ReconcileRule> RulesByProperty { get; }

    /// <summary>
    /// Policies keyed by property name for serialization.
    /// </summary>
    public IReadOnlyDictionary<string, Keep> PolicyByName { get; }

    /// <summary>
    /// Detailed policy descriptors keyed by property name.
    /// </summary>
    public IReadOnlyDictionary<string, ReconcileRule> PolicyDescriptorsByName { get; }

    /// <summary>
    /// Indicates whether auditing is enabled for the canonical type.
    /// </summary>
    public bool AuditEnabled { get; }

    /// <summary>
    /// True when an arrival bridging two or more existing canonical records is held instead of unioned
    /// (<see cref="CanonAttribute.HoldOnUnion"/>).
    /// </summary>
    public bool HoldOnUnion { get; }

    /// <summary>
    /// Retrieves metadata for the specified canonical model type.
    /// </summary>
    public static CanonModelRules For([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.NonPublicProperties)] Type modelType)
    {
        if (modelType is null)
        {
            throw new ArgumentNullException(nameof(modelType));
        }

        if (Cache.TryGetValue(modelType, out var cached))
        {
            return cached;
        }

        var created = Create(modelType);
        Cache[modelType] = created;
        return created;
    }

    /// <summary>
    /// Retrieves metadata for the specified canonical model type.
    /// </summary>
    public static CanonModelRules For<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.NonPublicProperties)] TModel>()
        where TModel : class
        => For(typeof(TModel));

    /// <summary>
    /// Attempts to retrieve a policy for the provided property metadata.
    /// </summary>
    public bool TryGetRule(PropertyInfo property, out ReconcileRule descriptor)
    {
        if (property is null)
        {
            throw new ArgumentNullException(nameof(property));
        }

        if (RulesByProperty.TryGetValue(property, out descriptor!))
        {
            return true;
        }

        if (PolicyDescriptorsByName.TryGetValue(property.Name, out descriptor!))
        {
            return true;
        }

        descriptor = null!;
        return false;
    }

    /// <summary>
    /// Attempts to retrieve a policy descriptor by property name.
    /// </summary>
    public bool TryGetRule(string propertyName, out ReconcileRule descriptor)
    {
        if (string.IsNullOrWhiteSpace(propertyName))
        {
            descriptor = null!;
            return false;
        }

        if (PolicyDescriptorsByName.TryGetValue(propertyName, out descriptor!))
        {
            return true;
        }

        descriptor = null!;
        return false;
    }

    /// <summary>
    /// Retrieves a policy descriptor by property name or returns <c>null</c> when not declared.
    /// </summary>
    public ReconcileRule? GetRuleOrDefault(string propertyName)
        => TryGetRule(propertyName, out var descriptor) ? descriptor : null;

    /// <summary>
    /// Retrieves a required policy descriptor by property name.
    /// </summary>
    public ReconcileRule GetRequiredRule(string propertyName)
    {
        if (TryGetRule(propertyName, out var descriptor))
        {
            return descriptor;
        }

        throw new KeyNotFoundException($"Canonical entity '{ModelType.Name}' does not declare a reconcile rule for property '{propertyName}'.");
    }

    private static CanonModelRules Create([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.NonPublicProperties)] Type modelType)
    {
        var properties = modelType.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (properties.Length == 0)
        {
            throw new InvalidOperationException($"Canonical entity '{modelType.Name}' does not define any discoverable properties.");
        }

        var orderedProperties = properties
            .Where(static property => property.GetIndexParameters().Length == 0)
            .ToArray();

        var keyProperties = orderedProperties
            .Where(static property => property.IsDefined(typeof(MatchKeyAttribute), inherit: true))
            .OrderBy(static property => DeclarationOrder.Of(property))
            .ToArray();

        if (keyProperties.Length == 0)
        {
            throw new InvalidOperationException($"Canonical entity '{modelType.Name}' must declare at least one [MatchKey] property.");
        }

        ValidateKeyProperties(keyProperties);

        var policyPairs = new Dictionary<PropertyInfo, ReconcileRule>();
        foreach (var property in orderedProperties)
        {
            var attribute = property.GetCustomAttribute<ReconcileAttribute>(inherit: true);
            if (attribute is null)
            {
                continue;
            }

            var descriptor = ResolveDescriptor(modelType, property, attribute);
            policyPairs[property] = descriptor;
        }

        // A property without an explicit policy still needs a winner when arrivals disagree.
        // Newest-wins is the honest default; leaving such fields unmerged made them silently
        // freeze on their first value while declared siblings reconciled around them.
        // Keys are identity, not conflict fields, and framework-owned base properties are
        // infrastructure, so neither participates in this default.
        var userDeclaredTypes = CollectUserDeclaredTypes(modelType);
        foreach (var property in orderedProperties)
        {
            if (policyPairs.ContainsKey(property)) continue;
            if (keyProperties.Contains(property)) continue;
            if (property.DeclaringType is null || !userDeclaredTypes.Contains(property.DeclaringType)) continue;
            if (!property.CanWrite || property.GetSetMethod(nonPublic: true) is null) continue;

            policyPairs[property] = new ReconcileRule(Keep.Latest, [], Keep.Latest);
        }

        var ruleByName = policyPairs.ToDictionary(static pair => pair.Key.Name, static pair => pair.Value.Kind, StringComparer.OrdinalIgnoreCase);
        var ruleDescriptorsByName = policyPairs.ToDictionary(static pair => pair.Key.Name, static pair => pair.Value, StringComparer.OrdinalIgnoreCase);
        var canonAttribute = modelType.GetCustomAttribute<CanonAttribute>(inherit: true);
        var auditEnabled = canonAttribute?.Audit ?? false;
        var holdOnUnion = canonAttribute?.HoldOnUnion ?? false;
        return new CanonModelRules(modelType, keyProperties, policyPairs, ruleByName, ruleDescriptorsByName, auditEnabled, holdOnUnion);
    }

    /// <summary>
    /// The model's own declaring types: the concrete type and any user-authored bases, stopping at the
    /// Canon framework boundary. Framework-declared properties (Id, metadata, state) never receive
    /// implicit aggregation policies.
    /// </summary>
    private static HashSet<Type> CollectUserDeclaredTypes(Type modelType)
    {
        var types = new HashSet<Type>();
        for (var t = (Type?)modelType; t is not null && t != typeof(object); t = t.BaseType)
        {
            if (t == typeof(CanonEntity) || t == typeof(Data.Core.Model.Entity) || t == typeof(Data.Core.Model.EntityBase)) break;
            types.Add(t);
        }
        return types;
    }

    private static void ValidateKeyProperties(IReadOnlyList<PropertyInfo> keyProperties)    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < keyProperties.Count; i++)
        {
            var property = keyProperties[i];
            if (!property.CanRead)
            {
                throw new InvalidOperationException($"Aggregation key property '{property.Name}' on '{property.DeclaringType?.Name}' must have a getter.");
            }

            if (property.GetGetMethod(nonPublic: true) is null)
            {
                throw new InvalidOperationException($"Aggregation key property '{property.Name}' on '{property.DeclaringType?.Name}' must expose a getter.");
            }

            if (!set.Add(property.Name))
            {
                throw new InvalidOperationException($"Duplicate match key property '{property.Name}' detected on '{property.DeclaringType?.Name}'.");
            }
        }
    }

    private static ReconcileRule ResolveDescriptor(Type modelType, PropertyInfo property, ReconcileAttribute attribute)
    {
        if (attribute.Kind == Keep.From)
        {
            var sources = attribute.ResolveSources();
            if (sources.Count == 0)
            {
                throw new InvalidOperationException($"Canonical entity '{modelType.Name}' property '{property.Name}' declares Keep.From but does not specify any Source or Sources.");
            }

            return new ReconcileRule(attribute.Kind, sources, Keep.Latest);
        }

        var resolvedSources = attribute.ResolveSources();
        if (resolvedSources.Count > 0)
        {
            throw new InvalidOperationException($"Canonical entity '{modelType.Name}' property '{property.Name}' declares {attribute.Kind} but also specifies authoritative sources. Sources may only be configured for Keep.From.");
        }

        return new ReconcileRule(attribute.Kind, [], Keep.Latest);
    }
}
