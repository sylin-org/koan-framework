using System.ComponentModel;
using System.Runtime.CompilerServices;
using Koan.Core.Composition;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Abstractions.Pipeline;

/// <summary>Host-owned managed-field declarations behind Koan's terse composition facade.</summary>
/// <remarks>
/// <see cref="Register"/> declares into the catalog of the host being composed and throws outside a composition.
/// Reads answer from the open composition first, then the bound host; a hostless read sees no fields.
/// </remarks>
public static class ManagedFieldRegistry
{
    public static bool IsEmpty => Current()?.IsEmpty ?? true;

    public static IReadOnlyList<ManagedFieldDescriptor> All => Current()?.All ?? [];

    public static void Register(ManagedFieldDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ValidateStorageName(descriptor.StorageName);
        Composition().Register(descriptor);
    }

    public static IReadOnlyList<ManagedFieldDescriptor> ForType(Type entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        return Current()?.ForType(entityType) ?? [];
    }

    /// <summary>
    /// The managed fields that apply to <paramref name="entityType"/> on the host <paramref name="services"/> belongs to.
    /// A reader that already holds its host's provider reads that host's catalog rather than the calling flow's.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static IReadOnlyList<ManagedFieldDescriptor> ForType(Type entityType, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentNullException.ThrowIfNull(services);
        return (services.GetService(typeof(ManagedFieldCatalog)) as ManagedFieldCatalog)?.ForType(entityType) ?? [];
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void EnsureAttached(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        Attach(services);
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static IReadOnlyList<ManagedFieldDescriptor> AllIn(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return FindAttached(services)?.All ?? [];
    }

    public static void ValidateStorageName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("A managed field StorageName must be a non-empty value.", nameof(name));
        EntityFamilyStorage.EnsureFieldAvailable(name, "A managed field");
        var stable = name[0] == '_' || !name.Any(char.IsUpper);
        if (!stable)
            throw new ArgumentException(
                $"Managed field StorageName '{name}' is not camel-case-stable. It must lead with '_' or contain no " +
                "uppercase letters, so the write literal and a camel-cased read leaf stay identical across adapters.",
                nameof(name));
    }

    private static ManagedFieldCatalog Composition()
        => KoanCompositionScope.Declare("ManagedFieldRegistry.Register", static () => new ManagedFieldCatalog());

    private static ManagedFieldCatalog Attach(IServiceCollection services)
        => KoanCompositionScope.Attach(services, static () => new ManagedFieldCatalog());

    private static ManagedFieldCatalog? FindAttached(IServiceCollection services)
        => KoanCompositionScope.Find<ManagedFieldCatalog>(services);

    // The open composition's catalog first, then the bound host's; a hostless read sees nothing because nothing can
    // have been declared without a host.
    private static ManagedFieldCatalog? Current() => KoanCompositionScope.Find<ManagedFieldCatalog>();

    internal sealed class ManagedFieldCatalog
    {
        private readonly object _gate = new();
        private readonly List<ManagedFieldDescriptor> _descriptors = [];
        private ConditionalWeakTable<Type, TypeFields> _byType = new();
        private volatile bool _isEmpty = true;

        public bool IsEmpty => _isEmpty;
        public IReadOnlyList<ManagedFieldDescriptor> All
        {
            get { lock (_gate) return _descriptors.OrderBy(static descriptor => descriptor.Priority).ToArray(); }
        }

        public void Register(ManagedFieldDescriptor descriptor)
        {
            lock (_gate)
            {
                if (_descriptors.Any(item => string.Equals(item.StorageName, descriptor.StorageName, StringComparison.Ordinal)))
                    return;
                _descriptors.Add(descriptor);
                _byType = new ConditionalWeakTable<Type, TypeFields>();
                _isEmpty = false;
            }
        }

        public IReadOnlyList<ManagedFieldDescriptor> ForType(Type type) =>
            _isEmpty ? [] : _byType.GetValue(type, Build).All;


        private TypeFields Build(Type type)
        {
            ManagedFieldDescriptor[] snapshot;
            lock (_gate) snapshot = _descriptors.ToArray();
            var all = snapshot.Where(item => item.AppliesTo(type)).OrderBy(static item => item.Priority).ToArray();
            return new TypeFields(all);
        }

        private sealed record TypeFields(IReadOnlyList<ManagedFieldDescriptor> All);
    }
}
