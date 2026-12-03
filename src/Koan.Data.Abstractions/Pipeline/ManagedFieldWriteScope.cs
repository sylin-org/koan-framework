namespace Koan.Data.Abstractions.Pipeline;

/// <summary>
/// The per-operation snapshot of managed-field values for the <b>current write</b> (DATA-0105 §3b, Seam 2).
/// The chokepoint (<c>EntityInterceptorPipeline</c>) computes the values once — reading ambient ONCE — and hands them to
/// its legacy store path (<c>LegacyPath</c>), which <see cref="Enter"/>s this scope immediately around the store call;
/// the relational Serialize-stage contract resolver reads <see cref="Current"/> (never live ambient) to inject the
/// managed keys into the persisted record. The scope is restored on dispose (set-around-inner-call).
///
/// <para>The values live in the one legacy store frame (<see cref="LegacyStoreAmbient"/>) beside the current operation:
/// a write scope keeps the frame's operation, and entering an operation starts a frame with no write values. Only
/// <c>LegacyPath</c> sets it (the vector facade enters operations for its own plane). D5c gives primitive stores these
/// values explicitly; the remaining connector readers of <see cref="Current"/>, <see cref="Overrides"/> and
/// <see cref="Effective"/> go with their phase-3 family rebuild.</para>
///
/// <para>AsyncLocal is copy-on-write per async context and System.Text.Json serialization is synchronous between
/// <see cref="Enter"/> and the inner write, so concurrent operations never bleed snapshots.</para>
/// </summary>
public static class ManagedFieldWriteScope
{
    /// <summary>
    /// The <b>guarded</b> isolation values for the current write (tenant / classification), or <c>null</c> when none
    /// is in scope. These are both injected AND enforced by the adapter's conflict-aware upsert (no cross-scope
    /// takeover). The guard reads exactly this set.
    /// </summary>
    public static IReadOnlyDictionary<string, object?>? Current => LegacyStoreAmbient.Current?.Values;

    /// <summary>
    /// The <b>unguarded</b> operation-override values for the current write (ARCH-0101 §4) — a mutable <i>state</i>
    /// field an operation rewrites, e.g. soft-delete's <c>__deleted = true</c>. Injected into the persisted record but
    /// NOT added to the conflict guard (the field is changing by design, so guarding it would reject the very write
    /// that sets it). <c>null</c> when no override is in scope.
    /// </summary>
    public static IReadOnlyDictionary<string, object?>? Overrides => LegacyStoreAmbient.Current?.Overrides;

    /// <summary>
    /// The values an injection site must persist: the guarded isolation values merged with the unguarded operation
    /// overrides. Adapters/serializers INJECT from this; the conflict guard reads only <see cref="Current"/>.
    /// <b>Isolation (<see cref="Current"/>) WINS on a key collision</b> — an unguarded override can never clobber a
    /// guarded isolation field (e.g. a mis-declared <c>OnDelete</c> on <c>__koan_tenant</c> cannot re-stamp the tenant
    /// through the unguarded channel); overrides only fill non-isolation keys. <c>null</c> when neither is in scope
    /// (the byte-identical fast path).
    /// </summary>
    public static IReadOnlyDictionary<string, object?>? Effective
    {
        get
        {
            var frame = LegacyStoreAmbient.Current;
            var cur = frame?.Values;
            var ov = frame?.Overrides;
            if (ov is null || ov.Count == 0) return cur;
            if (cur is null || cur.Count == 0) return ov;
            var merged = new Dictionary<string, object?>(cur, StringComparer.Ordinal);
            foreach (var kv in ov) if (!merged.ContainsKey(kv.Key)) merged[kv.Key] = kv.Value;   // isolation wins
            return merged;
        }
    }

    /// <summary>
    /// Enter a write scope. <paramref name="values"/> are the guarded isolation values; <paramref name="overrides"/>
    /// (optional) are the unguarded operation-override state values. The frame's operation is kept. Dispose restores the
    /// previous frame.
    /// </summary>
    internal static IDisposable Enter(IReadOnlyDictionary<string, object?> values, IReadOnlyDictionary<string, object?>? overrides = null)
    {
        ArgumentNullException.ThrowIfNull(values);
        var operation = LegacyStoreAmbient.Current?.Operation;
        return new Scope(LegacyStoreAmbient.Swap(new LegacyStoreAmbient.Frame(operation, values, overrides)));
    }

    /// <summary>
    /// Enter a write scope carrying ONLY unguarded operation-override values (no new isolation values) — the soft-delete
    /// rewrite path when the entity is not also isolation-scoped. The frame's operation and isolation values are kept.
    /// Dispose restores the previous frame.
    /// </summary>
    internal static IDisposable EnterOverrides(IReadOnlyDictionary<string, object?> overrides)
    {
        ArgumentNullException.ThrowIfNull(overrides);
        var frame = LegacyStoreAmbient.Current;
        return new Scope(LegacyStoreAmbient.Swap(new LegacyStoreAmbient.Frame(frame?.Operation, frame?.Values, overrides)));
    }

    private sealed class Scope(LegacyStoreAmbient.Frame? previous) : IDisposable
    {
        private bool _disposed;
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            LegacyStoreAmbient.Restore(previous);
        }
    }
}
