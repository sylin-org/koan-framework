using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;

namespace Koan.Data.Core.Pipeline;

/// <summary>
/// A generic, axis-agnostic <b>read-scoping seam</b> (DATA-0106, data 7's read-scope point). The
/// <c>EntityInterceptorPipeline</c> folds every registered contributor's predicate into every read (Query/Count and the
/// key-op IDOR lowering) of an entity, beside the equality its logical scope dimensions bind. A cross-cutting module
/// returns a <see cref="Filter"/> from what its <see cref="ReadScopeInput"/> holds: soft delete's hide-deleted, a
/// request's read filter, the TTL boundary, a moderation capability's <b>non-equality</b> row-visibility predicate. The
/// data core never names the axis; no registered contributor ⇒ the fold is empty ⇒ no-op (structural absence).
///
/// <para>This is <b>data, not behaviour</b> (descriptor-not-callback, [koan-design-principles]): the contributor
/// returns an immutable <see cref="Filter"/> + declares an isolation <see cref="RequiredIsolation"/>; it has no
/// channel to throw. The <b>facade owns fail-closed</b> (DATA-0106 §4): a contributor that yields a filter on an
/// adapter that cannot announce the capability — or cannot push the predicate at the store — fails closed there.</para>
/// </summary>
public interface IReadFilterContributor
{
    /// <summary>
    /// The predicate to AND-fold into every read of <paramref name="input"/>'s Entity, or <c>null</c> when this
    /// contributor imposes no constraint for what the input holds (off / host / not-applicable). Must be cheap — it
    /// runs on every read; cache per-type metadata. It reads only <paramref name="input"/>, never the ambient.
    /// </summary>
    Filter? ReadFilter(ReadScopeInput input);

    /// <summary>
    /// The isolation requirement this contributor needs the adapter to satisfy (the same
    /// <see cref="DataIsolationRequirement"/> enum <c>ManagedFieldDescriptor.RequiredIsolation</c> uses). When non-none,
    /// the facade fails closed if an active read on a non-isolating adapter occurs. <see cref="DataIsolationRequirement.None"/>
    /// is <b>not</b> a free pass: the facade still requires the folded filter to be fully pushable at the store (bias-to-strict, DATA-0106 §4).
    /// </summary>
    DataIsolationRequirement RequiredIsolation { get; }

    /// <summary>Whether this contributor represents an isolation/security scope (default true).</summary>
    bool IsIsolationScope => true;

    /// <summary>Whether this contributor applies to <paramref name="entityType"/> (default true).</summary>
    bool AppliesTo(System.Type entityType) => true;

    /// <summary>
    /// Does this contributor impose a read scope on <paramref name="entityType"/> that CANNOT be expressed as an
    /// equality cache-key segment — a viewer-context / NON-equality predicate (DATA-0106 §5)? An id-keyed cache namespace
    /// is equality-by-construction, so such an entity must be EXCLUDED from caching entirely (the cache decorates outside
    /// the read-filter chokepoint; a cache hit would serve a row the predicate hides). This is <b>ambient-independent</b>
    /// — a declared property of the axis, not derived from the current scope — so the cache can consult it at decorator
    /// construction (where there is no ambient). A predicate axis returns <c>true</c> for the types it scopes.
    /// Default-implemented to <c>false</c> so an equality-shaped contributor need not override it.
    /// </summary>
    bool ExcludesFromCache(System.Type entityType) => false;
}
