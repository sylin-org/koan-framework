using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.ComponentModel;
using System.Reflection;
using Koan.Core.Semantics;
using Koan.Core.Semantics.Contributions;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Core.Hosting.Registry;

/// <summary>
/// Central registry populated by source generators with compile-time manifests.
/// </summary>
public static partial class KoanRegistry
{
    private static readonly ConcurrentDictionary<Type, ServiceDiscoveryAdapterDescriptor> _serviceDiscoveryAdapters = new(TypeEqualityComparer.Instance);
    private static readonly ConcurrentDictionary<Type, SemanticComponentDescriptor> _semanticModules = new(TypeEqualityComparer.Instance);
    // Generic [KoanDiscoverable] discovery: implementer types keyed by the marked interface Type (ARCH-0086).
    private static readonly ConcurrentDictionary<Type, ConcurrentDictionary<Type, byte>> _discoveredImplementors = new(TypeEqualityComparer.Instance);
    private static readonly ConcurrentDictionary<Type, Action> _entityConfigurations = new(TypeEqualityComparer.Instance);
    private static readonly ConcurrentDictionary<Type, Action> _aiConfigurations = new(TypeEqualityComparer.Instance);
    private static readonly ConcurrentDictionary<Type, AiPlaybookDescriptor> _aiPlaybooks = new(TypeEqualityComparer.Instance);

    public static void RegisterServiceDiscoveryAdapters(IEnumerable<ServiceDiscoveryAdapterDescriptor> descriptors)
    {
        foreach (var descriptor in descriptors)
        {
            if (descriptor.ServiceType is null) continue;
            _serviceDiscoveryAdapters.TryAdd(descriptor.ServiceType, descriptor);
        }
    }

    /// <summary>Generated-code ABI for construction-free semantic module descriptors.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void RegisterSemanticModule(
        string id,
        Type implementationType,
        Func<KoanModule> factory,
        SemanticContributionBinding[]? contributionBindings = null,
        string[]? provides = null,
        string[]? requires = null,
        string[]? activatesWhen = null)
    {
        var descriptor = new SemanticComponentDescriptor(
            id,
            implementationType,
            factory,
            contributionBindings,
            provides,
            requires,
            activatesWhen);

        if (_semanticModules.TryGetValue(implementationType, out var existing))
        {
            if (existing.Id != descriptor.Id)
            {
                throw new InvalidOperationException(
                    $"Koan semantic module '{implementationType.FullName}' was registered with both '{existing.Id}' and '{descriptor.Id}'. " +
                    "Keep one concrete KoanModule as the assembly's activation owner.");
            }

            return;
        }

        _semanticModules.TryAdd(implementationType, descriptor);
    }

    /// <summary>
    /// Returns service discovery adapter descriptors registered for the current AppDomain.
    /// </summary>
    public static ServiceDiscoveryAdapterDescriptor[] GetServiceDiscoveryAdapters() => _serviceDiscoveryAdapters.Values.ToArray();

    internal static SemanticComponentDescriptor[] GetSemanticModuleDescriptors() =>
        _semanticModules.Values
            .OrderBy(static descriptor => descriptor.Id)
            .ToArray();

    /// <summary>
    /// Registers concrete implementers of a <c>[KoanDiscoverable]</c>-marked interface, keyed by that
    /// interface <see cref="Type"/>.
    /// </summary>
    public static void RegisterDiscoveredImplementors(Type contract, IEnumerable<Type> implementers)
    {
        if (contract is null) return;
        var set = _discoveredImplementors.GetOrAdd(contract, static _ => new ConcurrentDictionary<Type, byte>(TypeEqualityComparer.Instance));
        foreach (var type in implementers)
        {
            if (type is null) continue;
            set.TryAdd(type, 0);
        }
    }

    /// <summary>
    /// Returns the discovered concrete implementers of a <c>[KoanDiscoverable]</c>-marked interface.
    /// </summary>
    public static Type[] GetDiscoveredImplementors(Type contract)
        => contract is not null && _discoveredImplementors.TryGetValue(contract, out var set)
            ? set.Keys.ToArray()
            : Array.Empty<Type>();

    /// <summary>
    /// Returns the discovered implementers that may contribute to the host <paramref name="services"/> composes.
    /// </summary>
    public static Type[] GetDiscoveredImplementors(Type contract, IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var discovered = GetDiscoveredImplementors(contract);
        if (discovered.Length == 0) return discovered;

        var inactive = GetInactiveAssemblies(services);
        return inactive is null
            ? discovered
            : discovered.Where(type => !inactive.Contains(type.Assembly)).ToArray();
    }

    /// <summary>Generated-code ABI for compile-time <see cref="IConfiguredEntity"/> declarations.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void RegisterEntityConfiguration(Type entityType, Action configure)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentNullException.ThrowIfNull(configure);
        _entityConfigurations.TryAdd(entityType, configure);
    }

    internal static bool HasEntityConfiguration(Type entityType) => _entityConfigurations.ContainsKey(entityType);

    internal static KeyValuePair<Type, Action>[] GetEntityConfigurations(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var entries = _entityConfigurations
            .OrderBy(static entry => entry.Key.AssemblyQualifiedName, StringComparer.Ordinal)
            .ToArray();
        if (entries.Length == 0) return entries;

        var inactive = GetInactiveAssemblies(services);
        return inactive is null
            ? entries
            : entries.Where(entry => !inactive.Contains(entry.Key.Assembly)).ToArray();
    }

    /// <summary>Generated-code ABI for compile-time <c>Koan.AI.IConfiguredAi</c> declarations.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void RegisterAiConfiguration(Type aiType, Action configure)
    {
        ArgumentNullException.ThrowIfNull(aiType);
        ArgumentNullException.ThrowIfNull(configure);
        _aiConfigurations.TryAdd(aiType, configure);
    }

    internal static bool HasAiConfiguration(Type targetType) => _aiConfigurations.ContainsKey(targetType);

    public static KeyValuePair<Type, Action>[] GetAiConfigurations(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var entries = _aiConfigurations
            .OrderBy(static entry => entry.Key.AssemblyQualifiedName, StringComparer.Ordinal)
            .ToArray();
        if (entries.Length == 0) return entries;

        var inactive = GetInactiveAssemblies(services);
        return inactive is null
            ? entries
            : entries.Where(entry => !inactive.Contains(entry.Key.Assembly)).ToArray();
    }

    /// <summary>Generated-code ABI for compile-time <c>Koan.AI.AiPlaybook&lt;TIn, TOut&gt;</c> declarations.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void RegisterAiPlaybook(Type playbookType, Type inputType, Type outputType, Type[] workTypes, Type[] understandTypes)
    {
        ArgumentNullException.ThrowIfNull(playbookType);
        ArgumentNullException.ThrowIfNull(inputType);
        ArgumentNullException.ThrowIfNull(outputType);
        ArgumentNullException.ThrowIfNull(workTypes);
        ArgumentNullException.ThrowIfNull(understandTypes);
        _aiPlaybooks.TryAdd(
            playbookType,
            new AiPlaybookDescriptor(playbookType, inputType, outputType, workTypes, understandTypes));
    }

    public static AiPlaybookDescriptor[] GetAiPlaybooks(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var entries = _aiPlaybooks.Values
            .OrderBy(static descriptor => descriptor.PlaybookType.AssemblyQualifiedName, StringComparer.Ordinal)
            .ToArray();
        if (entries.Length == 0) return entries;

        var inactive = GetInactiveAssemblies(services);
        return inactive is null
            ? entries
            : entries.Where(descriptor => !inactive.Contains(descriptor.PlaybookType.Assembly)).ToArray();
    }

    private static HashSet<Assembly>? GetInactiveAssemblies(IServiceCollection services)
    {
        var constitution = services
            .Select(static descriptor => descriptor.ImplementationInstance)
            .OfType<SemanticCompositionSession>()
            .FirstOrDefault()?.Constitution;
        if (constitution is null || constitution.IsDegraded) return null;

        var active = constitution.ActiveDescriptors
            .Select(static descriptor => descriptor.ImplementationType.Assembly)
            .ToHashSet();
        var inactive = constitution.InactiveDescriptors
            .Select(static descriptor => descriptor.ImplementationType.Assembly)
            .Where(assembly => !active.Contains(assembly))
            .ToHashSet();
        return inactive.Count == 0 ? null : inactive;
    }

    internal static void ResetForTesting()
    {
        _serviceDiscoveryAdapters.Clear();
        _semanticModules.Clear();
        _discoveredImplementors.Clear();
        _entityConfigurations.Clear();
        _aiConfigurations.Clear();
        _aiPlaybooks.Clear();
    }

    public readonly record struct AiPlaybookDescriptor(Type PlaybookType, Type InputType, Type OutputType, Type[] WorkTypes, Type[] UnderstandTypes);

    public readonly record struct ServiceDiscoveryAdapterDescriptor(
        [param: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)]
        [property: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type ServiceType);

    private sealed class TypeEqualityComparer : IEqualityComparer<Type>
    {
        public static TypeEqualityComparer Instance { get; } = new();
        public bool Equals(Type? x, Type? y) => x == y;
        public int GetHashCode(Type obj) => obj.GetHashCode();
    }
}
