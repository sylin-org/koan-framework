using System.Reflection;
using Koan.Core.Hosting.Registry;
using Koan.Data.Abstractions;
using Koan.Data.Core.Model;

namespace Koan.Data.Core.Polymorphism;

/// <summary>
/// Entity-family type identities. The identifier is the descriptor's <see cref="EntityDescriptor.TypeId"/>, and a
/// family is its root descriptor's; this type only finds the Entities that have not been described yet (the generated
/// registry, then a reflection fallback for a stored identifier nothing else names).
/// </summary>
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public static class EntityTypeCatalog
{
    private static readonly object SyncGate = new();
    private static int _lastSyncedCount = -1;

    public static string TypeId(Type entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        var descriptor = EntityDescriptor.For(entityType);
        var id = descriptor.TypeId
            ?? throw new InvalidOperationException(
                $"Entity type '{entityType.FullName}' must be a concrete, closed class before it can be persisted.");
        descriptor.Family.Admit();
        return id;
    }

    public static Type Resolve(Type rootType, string storedId)
    {
        ArgumentNullException.ThrowIfNull(rootType);
        var family = EntityDescriptor.For(rootType).Family;
        if (string.IsNullOrWhiteSpace(storedId))
            throw new InvalidDataException("An Entity runtime-type identifier cannot be empty.");
        if (family.TryResolve(storedId, out var resolved)) return resolved;

        EnsureDiscovered();
        if (family.TryResolve(storedId, out resolved)) return resolved;

        family.EnsureReflectionFallback(LoadReflectionFallback);
        if (family.TryResolve(storedId, out resolved)) return resolved;

        throw new InvalidDataException(
            $"Stored Entity type '{storedId}' is not a registered concrete variant of '{family.Root.EntityType.FullName}'. " +
            "Refuse to materialize it as the root because doing so could erase variant fields on the next save.");
    }

    /// <summary>Describes <paramref name="entityType"/>, so its family knows it.</summary>
    public static void Register(Type entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        EntityDescriptor.For(entityType).Family.Admit();
    }

    public static bool HasVariants(Type rootType)
    {
        ArgumentNullException.ThrowIfNull(rootType);
        var family = EntityDescriptor.For(rootType).Family;
        EnsureDiscovered();
        return family.HasVariants;
    }

    internal static IReadOnlyList<Type> FamilyTypes(Type rootType)
    {
        ArgumentNullException.ThrowIfNull(rootType);
        var family = EntityDescriptor.For(rootType).Family;
        EnsureDiscovered();
        return family.Types;
    }

    private static void EnsureDiscovered()
    {
        var discovered = KoanRegistry.GetDiscoveredImplementors(typeof(IEntity));
        if (discovered.Length == Volatile.Read(ref _lastSyncedCount))
        {
            return;
        }

        lock (SyncGate)
        {
            discovered = KoanRegistry.GetDiscoveredImplementors(typeof(IEntity));
            if (discovered.Length == _lastSyncedCount)
            {
                return;
            }

            foreach (var candidate in discovered)
            {
                TryDescribe(candidate, rootType: null);
            }

            Volatile.Write(ref _lastSyncedCount, discovered.Length);
        }
    }

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage(
        "Trimming",
        "IL2026",
        Justification = "Dynamic/plugin compatibility fallback; generated Koan discovery is the trim-safe primary path.")]
    private static void LoadReflectionFallback(Type rootType)
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (assembly.IsDynamic) continue;
            Type[] types;
            try { types = assembly.GetTypes(); }
            catch (ReflectionTypeLoadException error)
            {
                types = error.Types.Where(static type => type is not null).Cast<Type>().ToArray();
            }
            catch { continue; }
            foreach (var candidate in types) TryDescribe(candidate, rootType);
        }
    }

    private static void TryDescribe(Type candidate, Type? rootType)
    {
        if (!candidate.IsClass || candidate.IsAbstract || candidate.ContainsGenericParameters) return;
        if (rootType is not null && !rootType.IsAssignableFrom(candidate)) return;
        if (!typeof(IEntity).IsAssignableFrom(candidate)) return;
        try { _ = EntityDescriptor.For(candidate); }
        catch (InvalidOperationException) { }
    }
}

/// <summary>
/// The concrete types of one Entity family, held by its root descriptor: every described descriptor with this root
/// and a <see cref="EntityDescriptor.TypeId"/>. Taken in again, once, when more Entities have been described since it
/// last looked, like the host catalog's child edges.
/// </summary>
internal sealed class EntityFamily
{
    private readonly object _gate = new();
    private Dictionary<string, Type> _byId = new(StringComparer.Ordinal);
    private Type[] _types = [];
    private int _admitted;
    private int _hasVariants;
    private Lazy<bool>? _reflectionFallback;

    internal EntityFamily(EntityDescriptor root) => Root = root;

    public EntityDescriptor Root { get; }

    public bool HasVariants
    {
        get
        {
            Admit();
            return Volatile.Read(ref _hasVariants) != 0;
        }
    }

    public IReadOnlyList<Type> Types
    {
        get
        {
            Admit();
            return Volatile.Read(ref _types);
        }
    }

    public bool TryResolve(string id, out Type type)
    {
        Admit();
        return Volatile.Read(ref _byId).TryGetValue(id, out type!);
    }

    public void EnsureReflectionFallback(Action<Type> load)
    {
        var created = new Lazy<bool>(() =>
        {
            load(Root.EntityType);
            return true;
        }, LazyThreadSafetyMode.ExecutionAndPublication);
        _ = Interlocked.CompareExchange(ref _reflectionFallback, created, null)?.Value ?? created.Value;
    }

    public void Admit()
    {
        if (EntityDescriptor.DescribedCount == Volatile.Read(ref _admitted)) return;
        lock (_gate)
        {
            var described = EntityDescriptor.Described(_admitted);
            if (described.Length == 0) return;

            Dictionary<string, Type>? byId = null;
            List<Type>? types = null;
            foreach (var descriptor in described)
            {
                if (descriptor.RootType != Root.EntityType || descriptor.TypeId is not { } id) continue;
                byId ??= new Dictionary<string, Type>(_byId, StringComparer.Ordinal);
                types ??= [.. _types];
                if (byId.TryGetValue(id, out var existing))
                    throw new InvalidOperationException(
                        $"Entity type identifier '{id}' is shared by '{existing.AssemblyQualifiedName}' and " +
                        $"'{descriptor.EntityType.AssemblyQualifiedName}'. Use unique assembly-simple and full type names.");
                if (byId.Count >= Infrastructure.Constants.Defaults.EntityTypesPerRoot)
                    throw new InvalidOperationException(
                        $"Entity root '{Root.EntityType.FullName}' exceeds the bounded family catalog of " +
                        $"{Infrastructure.Constants.Defaults.EntityTypesPerRoot} types. Split the family deliberately.");
                byId.Add(id, descriptor.EntityType);
                types.Add(descriptor.EntityType);
                if (descriptor.IsVariant) Volatile.Write(ref _hasVariants, 1);
            }

            if (byId is not null)
            {
                Volatile.Write(ref _byId, byId);
                Volatile.Write(ref _types, types!.ToArray());
            }

            Volatile.Write(ref _admitted, _admitted + described.Length);
        }
    }
}
