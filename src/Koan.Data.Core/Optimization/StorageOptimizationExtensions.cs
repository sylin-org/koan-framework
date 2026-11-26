using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using Koan.Data.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Core.Optimization;

/// <summary>
/// Extensions for accessing storage optimization metadata.
/// </summary>
public static class StorageOptimizationExtensions
{
    // Optimization analysis is a pure function of (TEntity, TKey) types — no SP dependence —
    // so a static cache by type pair is safe regardless of how many service providers exist.
    private static readonly ConditionalWeakTable<Type, KeyOptimizations> Cache = new();

    /// <summary>
    /// Gets storage optimization info for an entity type. Analysis runs once per (TEntity, TKey).
    /// </summary>
    public static StorageOptimizationInfo GetStorageOptimization<TEntity, TKey>(this IServiceProvider serviceProvider)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        _ = serviceProvider; // signature preserved for source compatibility; analysis is SP-independent
        return GetStorageOptimization(typeof(TEntity), typeof(TKey));
    }

    /// <summary>
    /// Type-based storage optimization lookup (DATA-0098). Identical analysis to the generic overload;
    /// used by <see cref="IdentityEncoding"/> to resolve a parent reference's strategy from its runtime
    /// <see cref="Type"/>. Cached per (entityType, keyType).
    /// </summary>
    public static StorageOptimizationInfo GetStorageOptimization(Type entityType, Type keyType)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentNullException.ThrowIfNull(keyType);
        return Cache.GetValue(entityType, static _ => new KeyOptimizations()).For(entityType, keyType);
    }

    /// <summary>
    /// Analyzes an entity type for storage optimization at startup.
    /// Only string-keyed entities can be optimized.
    /// </summary>
    private static StorageOptimizationInfo AnalyzeEntityOptimization(Type entityType, Type keyType)
    {
        // Only optimize string-keyed entities
        if (keyType != typeof(string))
        {
            return StorageOptimizationInfo.None;
        }

        // Get ID property name from framework metadata
        var idSpec = AggregateMetadata.GetIdSpec(entityType);
        if (idSpec == null)
        {
            return StorageOptimizationInfo.None;
        }

        // Check for OptimizeStorageAttribute
        var optimizeAttr = entityType.GetCustomAttribute<OptimizeStorageAttribute>(inherit: true);
        if (optimizeAttr != null)
        {
            // Explicit attribute present - respect its settings
            if (optimizeAttr.OptimizationType == StorageOptimizationType.Guid)
            {
                return new StorageOptimizationInfo
                {
                    OptimizationType = StorageOptimizationType.Guid,
                    IdPropertyName = idSpec.Prop.Name,
                    Reason = optimizeAttr.Reason
                };
            }
            else if (optimizeAttr.OptimizationType == StorageOptimizationType.None)
            {
                // Explicitly disabled optimization
                return new StorageOptimizationInfo
                {
                    OptimizationType = StorageOptimizationType.None,
                    IdPropertyName = idSpec.Prop.Name,
                    Reason = optimizeAttr.Reason
                };
            }
        }


        // Smart detection for Entity<> vs Entity<,string> pattern
        // Only optimize Entity<Model> (implicit string), NOT Entity<Model, string> (explicit string)
        if (keyType == typeof(string))
        {
            return AnalyzeStringKeyedEntity(entityType, idSpec.Prop.Name);
        }

        return StorageOptimizationInfo.None;
    }

    /// <summary>
    /// Analyzes string-keyed entities to determine if they should be optimized.
    /// Entities inheriting <see cref="Model.Entity"/> (auto-GUID v7) receive GUID optimization,
    /// whereas direct <see cref="Model.Entity{TKey}"/> (<c>Entity&lt;string&gt;</c>) or
    /// <see cref="IEntity{TKey}"/> (<c>IEntity&lt;string&gt;</c>) keep explicit string keys.
    /// </summary>
    private static StorageOptimizationInfo AnalyzeStringKeyedEntity(Type entityType, string idPropertyName)
    {
        if (typeof(Model.Entity).IsAssignableFrom(entityType))
        {
            return new StorageOptimizationInfo
            {
                OptimizationType = StorageOptimizationType.Guid,
                IdPropertyName = idPropertyName,
                Reason = "Automatic GUID optimization for Entity base class (implicit auto-GUID string key)"
            };
        }

        if (typeof(Model.Entity<string>).IsAssignableFrom(entityType))
        {
            return new StorageOptimizationInfo
            {
                OptimizationType = StorageOptimizationType.None,
                IdPropertyName = idPropertyName,
                Reason = "No optimization for Entity<string> base class (explicit string key choice)"
            };
        }

        return new StorageOptimizationInfo
        {
            OptimizationType = StorageOptimizationType.None,
            IdPropertyName = idPropertyName,
            Reason = "No optimization for direct IEntity<string> implementation (explicit string choice)"
        };
    }

    private sealed class KeyOptimizations
    {
        private readonly ConditionalWeakTable<Type, Optimization> _keys = new();
        public StorageOptimizationInfo For(Type entityType, Type keyType) =>
            _keys.GetValue(keyType, type => new Optimization(AnalyzeEntityOptimization(entityType, type))).Value;
    }

    private sealed record Optimization(StorageOptimizationInfo Value);
}
