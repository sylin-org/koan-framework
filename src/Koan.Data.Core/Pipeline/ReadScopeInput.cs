using Koan.Core.Context;
using Koan.Data.Core.Model;

namespace Koan.Data.Core.Pipeline;

/// <summary>
/// What a read-scope contributor may use (data 7): the Entity it scopes, the logical scope values the operation bound,
/// the <see cref="KoanContext"/> frame captured at the operation's entry (a module reads its own slot from it, never the
/// ambient), and the operation's clock. A contributor reads nothing else, by shape.
/// </summary>
/// <param name="Entity">The Entity the read scopes.</param>
/// <param name="Values">The logical scope values bound at the operation's entry (managed storage name to value), or null.</param>
/// <param name="Frame">The flow's context, captured at the operation's entry.</param>
/// <param name="Clock">The operation's clock: the unit of work's inside one, else the host's.</param>
public sealed record ReadScopeInput(
    EntityDescriptor Entity,
    IReadOnlyDictionary<string, object?>? Values,
    KoanContextFrame Frame,
    TimeProvider Clock)
{
    /// <summary>
    /// The input for a check that runs at its own entry, outside a data operation (a boot preflight, a diagnostic, a
    /// cache decision): the flow's context captured now, no bound values, and the ambient clock.
    /// </summary>
    public static ReadScopeInput Now(Type entityType) => Now(EntityDescriptor.For(entityType));

    /// <inheritdoc cref="Now(Type)"/>
    public static ReadScopeInput Now(EntityDescriptor entity)
        => new(entity, null, KoanContext.Capture(), EntityContext.Clock);
}
