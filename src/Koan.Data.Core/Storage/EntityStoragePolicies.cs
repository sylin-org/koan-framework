using System.Reflection;
using Koan.Core.Hosting.App;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Core.Polymorphism;
using Koan.Data.Core.Model;

namespace Koan.Data.Core;

/// <summary>The policy for callers that hold only a Type (Web, OpenAPI, client.mjs, MCP).</summary>
/// <remarks>
/// <see cref="For"/> resolves the same route decision <see cref="IDataService"/> makes for every operation and applies
/// <see cref="EffectiveStoragePolicy.Resolve"/> to its source plan, which is exactly what the Entity's pipeline enforces.
/// It constructs no repository, so describing an Entity outward never activates its route or adds its source to
/// readiness (DATA-0183).
/// </remarks>
public static class EntityStoragePolicies
{
    private const string PolicyOperation = "entity storage policy";

    /// <summary>The Entity's policy on its active route under the ambient EntityContext. Pure: resolves the route
    /// decision and constructs no repository. A family variant answers with its root's policy.</summary>
    /// <param name="entityType">An Entity type: a root, or a variant of an Entity family.</param>
    /// <exception cref="InvalidOperationException">The type is a variant that declares its own Layout or ReadOnly
    /// (<see cref="StoragePolicyCodes.VariantDeclaration"/>), or its route cannot be resolved.</exception>
    public static EffectiveStoragePolicy For(Type entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        var descriptor = EntityDescriptor.For(entityType);
        if (descriptor.IsVariant) RefuseVariantDeclaration(entityType);
        var root = descriptor.RootType;
        var registry = AppHost.GetRequiredService<DataSourceRegistry>(PolicyOperation);
        var services = AppHost.Current!;
        var binding = AdapterResolver.ResolveDecisionForEntity(root, services, registry).Binding
            ?? throw new InvalidOperationException("The resolved Data route did not carry an operation binding.");
        return EffectiveStoragePolicy.Resolve(root, binding.Plan);
    }

    /// <summary>
    /// Refuses an Entity-family variant that declares its own <c>[Storage(Layout = ...)]</c> other than Document, or
    /// <c>[Storage(ReadOnly = true)]</c> (F0e): a variant shares its root's table and pipeline, so it takes the root's
    /// policy. A type that is not a variant is never refused.
    /// </summary>
    internal static void RefuseVariantDeclaration(Type entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        // A declaration the descriptor refuses was warned of at composition and answers at its first use.
        if (!Model.EntityDescriptor.TryFor(entityType, out var declared) || !declared.Policy.DeclaresStorage) return;
        var descriptor = EntityDescriptor.For(entityType);
        if (!descriptor.IsVariant) return;

        var variant = entityType.FullName ?? entityType.Name;
        var root = descriptor.RootType.FullName ?? descriptor.RootType.Name;
        throw new InvalidOperationException(
            $"{StoragePolicyCodes.VariantDeclaration}: {variant} is a variant of Entity family {root} and is stored with " +
            $"it, so it takes {root}'s layout and read-only policy. Move Layout/ReadOnly to [Storage] on {root}, or make " +
            $"{variant} its own Entity root.");
    }
}
