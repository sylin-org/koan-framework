using Koan.Cache.Abstractions.Policies;
using Koan.Cache.Abstractions.Primitives;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Core;
using Koan.Data.Core.Pipeline;

namespace Koan.Cache.Entity;

/// <summary>
/// Owns the one host-level decision for whether and how an Entity cache entry exists.
/// Repository decoration and explicit eviction consume the same resolved plan.
/// </summary>
internal sealed class EntityCachePlan(
    ICachePolicyRegistry policyRegistry,
    IFieldTransformInspector fieldTransforms,
    IEnumerable<IReadFilterContributor> readContributors)
{
    private readonly IReadOnlyList<IReadFilterContributor> _readContributors = readContributors.ToArray();

    /// <summary>Resolves every declared Entity entry policy once, in deterministic type order.</summary>
    public IReadOnlyList<Resolution> ResolveAll()
        => policyRegistry.GetAllPolicies()
            .Where(static policy =>
                policy.DeclaringType is not null
                && policy.Scope == CacheScope.Entity
                && policy.Strategy != CacheStrategy.NoCache)
            .Select(static policy => policy.DeclaringType!)
            .Distinct()
            .OrderBy(static type => type.FullName ?? type.Name, StringComparer.Ordinal)
            .Select(TryResolve)
            .OfType<Resolution>()
            .ToArray();

    public Resolution? TryResolve(Type entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);

        var policy = policyRegistry.GetPoliciesFor(entityType)
            .FirstOrDefault(static candidate =>
                candidate.Scope == CacheScope.Entity && candidate.Strategy != CacheStrategy.NoCache);
        if (policy is null)
        {
            return null;
        }

        return new Resolution(
            entityType,
            policy,
            CacheKeyTemplate.For(policy.KeyTemplate),
            ResolveExclusion(entityType),
            IsReadScoped);
    }

    public Resolution Require(Type entityType)
    {
        var plan = TryResolve(entityType)
            ?? throw new InvalidOperationException(
                $"Entity '{entityType.Name}' has no active Entity cache policy. " +
                "Add [Cacheable] or an Entity-scoped [CachePolicy] before requesting entry eviction.");

        if (plan.ExclusionReason is not null)
        {
            throw new InvalidOperationException(
                $"Entity '{entityType.Name}' is excluded from caching because {plan.ExclusionReason}. " +
                "No cache entry can exist, so explicit entry eviction is unavailable.");
        }

        return plan;
    }

    private string? ResolveExclusion(Type entityType)
    {
        if (fieldTransforms.HasTransformsFor(entityType))
        {
            return "its stored representation is transformed before the Data facade restores it";
        }

        // SEC-0045 §3: an entry holds the restored Entity, so a member that may not leave to a cache keeps it out.
        if (Koan.Data.Core.Model.EntityDescriptor.TryFor(entityType, out var descriptor)
            && descriptor.Withholds(Koan.Data.Abstractions.Annotations.Egress.Cache) is { } withheld)
        {
            return $"member '{withheld}' may not leave to a cache in the clear";
        }

        if (!ManagedFieldRegistry.IsEmpty)
        {
            var managed = ManagedFieldRegistry.ForType(entityType);
            if (managed.Count > 0)
            {
                return $"read-scope axis '{managed[0].StorageName}' is not an equality key segment";
            }
        }

        foreach (var contributor in _readContributors)
        {
            if (contributor.ExcludesFromCache(entityType))
            {
                return "a read-scope predicate cannot be represented by an equality cache key";
            }
        }

        return null;
    }

    private bool IsReadScoped(ReadScopeInput input)
    {
        foreach (var contributor in _readContributors)
            if (contributor.ReadFilter(input) is not null)
                return true;
        return false;
    }

    internal sealed class Resolution(
        Type entityType,
        CachePolicyDescriptor policy,
        CacheKeyTemplate template,
        string? exclusionReason,
        Func<ReadScopeInput, bool> readScoped)
    {
        public Type EntityType { get; } = entityType;

        public string EntityName { get; } = CacheKey.EntityTypeName(entityType);

        public CachePolicyDescriptor Policy { get; } = policy;

        public string? ExclusionReason { get; } = exclusionReason;

        /// <summary>
        /// True when a read contributor narrows this Entity for the captured operation. A scoped operation must bypass the
        /// global id cache even when the contributor's applicability is dynamic rather than type-declared at boot.
        /// </summary>
        public bool IsReadScoped(ReadScopeInput input) => readScoped(input);

        public bool TryBuildKey(
            object? entity,
            object? id,
            EntityContext.ContextState? context,
            string? routeNamespace,
            out CacheKey key)
        {
            var ambient = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["Id"] = id,
                ["Key"] = id,
                ["TypeName"] = EntityName,
                ["Partition"] = string.IsNullOrWhiteSpace(context?.Partition) ? "_" : context.Partition,
                ["Source"] = string.IsNullOrWhiteSpace(context?.Source) ? "_" : context.Source,
            };

            if (entity is not null)
            {
                ambient["Entity"] = entity;
            }

            var formatted = template.TryFormat(entity, ambient, out _);
            if (formatted is null)
            {
                key = default;
                return false;
            }

            key = new CacheKey(string.IsNullOrWhiteSpace(routeNamespace)
                ? formatted
                : $"{routeNamespace}:{formatted}");
            return true;
        }
    }
}
