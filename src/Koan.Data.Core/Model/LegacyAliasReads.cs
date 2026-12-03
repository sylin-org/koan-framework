using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Koan.Core.Diagnostics;
using Koan.Core.Hosting.App;

namespace Koan.Data.Core.Model;

/// <summary>
/// Reads of a record through a <c>[RenamedFrom]</c> prior name: the drift and alias facts they publish, and the scope
/// <c>TEntity.Schema.Backfill()</c> opens to learn which rows it must rewrite. The names themselves are the members'
/// <see cref="EntityMember.PriorNames"/>.
/// </summary>
public static class LegacyAliasReads
{
    private static readonly AsyncLocal<Tracker?> CurrentTracker = new();
    private static readonly ConditionalWeakTable<IKoanRuntimeFactRecorder, ConcurrentDictionary<(Type, string, string), byte>> EmittedDriftFacts = new();
    private static readonly ConditionalWeakTable<IKoanRuntimeFactRecorder, ConcurrentDictionary<Type, byte>> EmittedAliasFacts = new();

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void Notify(Type entityType, string canonicalPropertyName, string priorName)
        => NotifyCore(entityType, canonicalPropertyName, priorName, instance: null);

    internal static void Notify(Type entityType, string canonicalPropertyName, string priorName, object? instance)
        => NotifyCore(entityType, canonicalPropertyName, priorName, instance);

    internal static Tracker Enter()
    {
        var prior = CurrentTracker.Value;
        var tracker = new Tracker(prior);
        CurrentTracker.Value = tracker;
        return tracker;
    }

    internal static void PublishAliasesFact(EntityDescriptor descriptor)
    {
        if (!descriptor.HasRenamedMembers) return;
        var recorder = AppHost.Current?.GetService(typeof(IKoanRuntimeFactRecorder)) as IKoanRuntimeFactRecorder;
        if (recorder is null) return;
        PublishAliasesFactCore(recorder, descriptor);
    }

    private static void PublishAliasesFactCore(IKoanRuntimeFactRecorder recorder, EntityDescriptor descriptor)
    {
        if (!EmittedAliasFacts.GetOrCreateValue(recorder).TryAdd(descriptor.EntityType, 0)) return;
        var entityFullName = descriptor.EntityType.FullName ?? descriptor.EntityType.Name;
        var renamed = descriptor.Members.Where(static m => m.PriorNames.Count > 0).ToArray();
        var aliasDesc = string.Join(", ", renamed.Select(static m => $"{m.Name}<-{string.Join('|', m.PriorNames)}"));
        recorder.Record(new KoanFactDescriptor(
            Infrastructure.Constants.Diagnostics.Codes.SchemaAliases,
            KoanFactKind.Capability,
            KoanFactState.Observed,
            $"schema:{entityFullName}",
            $"Entity {descriptor.EntityType.Name} declares {renamed.Length} [RenamedFrom] alias mapping(s): {aliasDesc}.",
            Infrastructure.Constants.Diagnostics.Reasons.RenamedFromAliases,
            null,
            "Koan.Data.Core.Model",
            entityFullName));
    }

    private static void NotifyCore(Type entityType, string canonicalPropertyName, string priorName, object? instance)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentException.ThrowIfNullOrEmpty(canonicalPropertyName);
        ArgumentException.ThrowIfNullOrEmpty(priorName);

        if (CurrentTracker.Value is { } tracker)
        {
            if (instance is not null)
                tracker.MarkInstance(instance);
            else
                tracker.MarkUnattributedHit();
        }

        var recorder = AppHost.Current?.GetService(typeof(IKoanRuntimeFactRecorder)) as IKoanRuntimeFactRecorder;
        if (recorder is null) return;

        if (EntityDescriptor.TryFor(entityType, out var descriptor) && descriptor.HasRenamedMembers)
            PublishAliasesFactCore(recorder, descriptor);

        var key = (entityType, canonicalPropertyName, priorName);
        if (!EmittedDriftFacts.GetOrCreateValue(recorder).TryAdd(key, 0)) return;

        var entityFullName = entityType.FullName ?? entityType.Name;
        recorder.Record(new KoanFactDescriptor(
            Infrastructure.Constants.Diagnostics.Codes.SchemaDrift,
            KoanFactKind.Capability,
            KoanFactState.Observed,
            $"schema:{entityFullName}:{canonicalPropertyName}",
            $"Entity {entityType.Name}.{canonicalPropertyName} read from legacy alias '{priorName}'.",
            Infrastructure.Constants.Diagnostics.Reasons.LegacyAliasRead,
            $"Run {entityType.Name}.Schema.Backfill() to rewrite legacy records to '{canonicalPropertyName}'.",
            "Koan.Data.Core.Model",
            $"{entityFullName}:{canonicalPropertyName}:{priorName}"));
    }

    internal sealed class Tracker : IDisposable
    {
        private readonly Tracker? _prior;
        private readonly object _gate = new();
        private HashSet<object>? _dirtyInstances;
        private int _unattributedHits;
        private int _disposed;

        internal Tracker(Tracker? prior)
            => _prior = prior;

        public bool HasUnattributedHit => Volatile.Read(ref _unattributedHits) != 0;

        public bool HasAnyHit
        {
            get
            {
                if (HasUnattributedHit) return true;
                lock (_gate) return _dirtyInstances is { Count: > 0 };
            }
        }

        public void MarkInstance(object instance)
        {
            lock (_gate)
            {
                _dirtyInstances ??= new HashSet<object>(ReferenceEqualityComparer.Instance);
                _dirtyInstances.Add(instance);
            }
        }

        public void MarkUnattributedHit()
            => Interlocked.Exchange(ref _unattributedHits, 1);

        public bool IsInstanceMarked(object instance)
        {
            lock (_gate) return _dirtyInstances is not null && _dirtyInstances.Contains(instance);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0 && ReferenceEquals(CurrentTracker.Value, this))
            {
                CurrentTracker.Value = _prior;
            }
        }
    }
}
