using System;
using System.Collections.Concurrent;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core.Pipeline;

namespace Koan.Data.Core.Axes;

/// <summary>
/// The generic <see cref="IReadFilterContributor"/> a <see cref="Axis.Reads"/> declaration expands to (ARCH-0101 §7).
/// It reproduces a hand-written non-equality read contributor (e.g. <c>SoftDeleteReadContributor</c>) EXACTLY:
/// <c>ReadFilter(input) = Applies(input.Entity) ? predicate(input) : null</c>, a hard-bound isolation <see cref="RequiredIsolation"/>,
/// and <c>ExcludesFromCache(t) = Applies(t)</c> (a viewer-context predicate cannot be an equality cache key, DATA-0106 §5).
///
/// <para>The <see cref="Axis.AppliesTo"/> decision is <b>ambient-independent</b> (a stable type→bool), so it is
/// memoized per type — honouring the <see cref="IReadFilterContributor.ReadFilter"/> contract ("Must be cheap … cache
/// per-type metadata") at the hot read plane, mirroring <c>ManagedFieldRegistry.ForType</c>. The predicate itself is
/// operation-dependent (it reads its <see cref="ReadScopeInput"/>) and is therefore evaluated each call, never cached.</para>
///
/// <para>Registered with a plain <c>services.Add(Singleton&lt;IReadFilterContributor&gt;(instance))</c> — NOT
/// <c>TryAddEnumerable</c>, which dedups by implementation type and would collapse every axis's contributor into one
/// (a silent read-scope hole when two predicate axes are active). See <c>DataAxisExpander</c>.</para>
/// </summary>
internal sealed class DelegatingReadFilterContributor : IReadFilterContributor
{
    private readonly Func<Type, bool> _appliesTo;
    private readonly Func<ReadScopeInput, Filter?> _predicate;
    private readonly DataIsolationRequirement _isolation;
    private readonly ConcurrentDictionary<Type, bool> _applies = new();

    /// <summary>The logical axis id — for diagnostics and the boot-report / <c>.Explain</c> projection (Phase E).</summary>
    public string AxisId { get; }

    public DelegatingReadFilterContributor(string axisId, Func<Type, bool> appliesTo, Func<ReadScopeInput, Filter?> predicate, DataIsolationRequirement isolation)
    {
        AxisId = axisId ?? throw new ArgumentNullException(nameof(axisId));
        _appliesTo = appliesTo ?? throw new ArgumentNullException(nameof(appliesTo));
        _predicate = predicate ?? throw new ArgumentNullException(nameof(predicate));
        _isolation = isolation;
    }

    // Type-plane memo: AppliesTo is ambient-independent ⇒ a safe forever-cache (no closure alloc per call).
    private bool Applies(Type entityType) => _applies.GetOrAdd(entityType, static (t, f) => f(t), _appliesTo);

    public Filter? ReadFilter(ReadScopeInput input) => Applies(input.Entity.EntityType) ? _predicate(input) : null;

    public DataIsolationRequirement RequiredIsolation => _isolation;

    public bool ExcludesFromCache(Type entityType) => Applies(entityType);
}
