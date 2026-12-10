using System;
using System.Collections.Concurrent;
using System.Linq;

namespace Koan.Web.Authorization;

/// <summary>
/// SEC-0043: answers one question about an Entity type, once per type: does it DECLARE a read restriction? A projection that
/// is a capability surface by default (media delivery) honors the entity gate only for an Entity that declares one, and
/// otherwise skips the gate call entirely.
/// </summary>
/// <remarks>
/// A read restriction is declared when the compiled read gate (<see cref="IAccessGateCache"/>: <c>[Access]</c>, the lowered
/// legacy floor, an <see cref="EntityAccess{TEntity}"/> read gate) is not open to anyone, or when the Entity's
/// <see cref="EntityAccess{TEntity}"/> realization declares a read row constraint. The constraint is probed on an unbound
/// realization, as the gate cache probes the gate, so a constraint that depends on the caller counts as declared.
/// A realization that cannot be probed counts as declared: the answer fails closed.
/// </remarks>
public sealed class EntityReadRestrictions(IAccessGateCache gates, EntityAccessRegistry realizations)
{
    private readonly ConcurrentDictionary<Type, bool> _declared = new();

    /// <summary>Whether <paramref name="entityType"/> declares a read restriction. Computed once per type.</summary>
    public bool Declared(Type entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        return _declared.GetOrAdd(entityType, Compute);
    }

    private bool Compute(Type entityType)
    {
        var read = gates.GetOrCompile(entityType).For(EntityAuthorizeActions.Read);
        if (!read.IsOpen && !read.AnyOf.Any(bag => bag.Anyone)) return true;

        if (realizations.For(entityType) is not { } realization) return false;
        try
        {
            return ((IEntityAccessRealization)Activator.CreateInstance(realization)!).ConstrainsRead();
        }
        catch (Exception)
        {
            return true;
        }
    }
}
