using System.Linq.Expressions;
using System.Reflection;
using Koan.Data.Core.Model;

namespace Koan.Data.Core.Mutation;

/// <summary>
/// Fluent typed mutator recorded once and applied to a loaded entity instance during <c>Entity.Mutate</c>
/// (supports held transactions, deferred transactions, and bounded <c>[Version]</c> CAS retries).
/// </summary>
public sealed class EntityMutator<TEntity>
    where TEntity : class
{
    private readonly List<Func<TEntity, bool>> _operations = new();

    internal EntityMutator()
    {
    }

    internal bool Apply(TEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        var mutated = false;
        for (var i = 0; i < _operations.Count; i++)
        {
            if (_operations[i](entity))
                mutated = true;
        }
        return mutated;
    }

    /// <summary>Executes <paramref name="configure"/> only when <paramref name="predicate"/> matches the loaded row.</summary>
    public EntityMutator<TEntity> When(Func<TEntity, bool> predicate, Action<EntityMutator<TEntity>> configure)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        ArgumentNullException.ThrowIfNull(configure);
        var nested = new EntityMutator<TEntity>();
        configure(nested);

        _operations.Add(entity => predicate(entity) && nested.Apply(entity));
        return this;
    }

    /// <summary>Sets the selected property to <paramref name="value"/>.</summary>
    public EntityMutator<TEntity> Set<TValue>(Expression<Func<TEntity, TValue>> member, TValue value)
    {
        var chain = ResolveMemberChain(member);
        var leaf = chain[^1];
        if (leaf.GetSetMethod(nonPublic: true) is null)
            throw new InvalidOperationException($"Property '{typeof(TEntity).Name}.{leaf.Name}' is not writable.");

        _operations.Add(entity =>
        {
            var owner = NavigateOwner(entity, chain, createMissing: false);
            if (owner is null)
                throw new InvalidOperationException($"Cannot set '{leaf.Name}' on '{typeof(TEntity).Name}' because an intermediate member is null.");
            leaf.SetValue(owner, value);
            return true;
        });
        return this;
    }

    /// <summary>Sets the selected property to <paramref name="value"/> only if it differs from the current value.</summary>
    public EntityMutator<TEntity> SetIfDifferent<TValue>(Expression<Func<TEntity, TValue>> member, TValue value)
    {
        var chain = ResolveMemberChain(member);
        var leaf = chain[^1];
        if (!leaf.CanRead || leaf.GetSetMethod(nonPublic: true) is null)
            throw new InvalidOperationException($"Property '{typeof(TEntity).Name}.{leaf.Name}' must be readable and writable.");

        _operations.Add(entity =>
        {
            var owner = NavigateOwner(entity, chain, createMissing: false);
            if (owner is null)
                throw new InvalidOperationException($"Cannot set '{leaf.Name}' on '{typeof(TEntity).Name}' because an intermediate member is null.");
            var current = leaf.GetValue(owner) is TValue typed ? typed : default!;
            if (EqualityComparer<TValue>.Default.Equals(current, value))
                return false;
            leaf.SetValue(owner, value);
            return true;
        });
        return this;
    }

    /// <summary>Increments an <see cref="int"/> property by <paramref name="delta"/>.</summary>
    public EntityMutator<TEntity> Inc(Expression<Func<TEntity, int>> member, int delta = 1)
        => IncCore(member, delta, static (current, d) => checked(current + d));

    /// <summary>Increments a <see cref="long"/> property by <paramref name="delta"/>.</summary>
    public EntityMutator<TEntity> Inc(Expression<Func<TEntity, long>> member, long delta = 1L)
        => IncCore(member, delta, static (current, d) => checked(current + d));

    /// <summary>Increments a <see cref="decimal"/> property by <paramref name="delta"/>.</summary>
    public EntityMutator<TEntity> Inc(Expression<Func<TEntity, decimal>> member, decimal delta = 1m)
        => IncCore(member, delta, static (current, d) => checked(current + d));

    /// <summary>Increments a <see cref="double"/> property by <paramref name="delta"/>.</summary>
    public EntityMutator<TEntity> Inc(Expression<Func<TEntity, double>> member, double delta = 1.0)
        => IncCore(member, delta, static (current, d) => current + d);

    /// <summary>Appends <paramref name="item"/> to a <see cref="List{T}"/> property.</summary>
    public EntityMutator<TEntity> Append<TItem>(Expression<Func<TEntity, List<TItem>>> member, TItem item)
        => AppendCollectionCore(member, item);

    /// <summary>Appends <paramref name="item"/> to an <see cref="IList{T}"/> property.</summary>
    public EntityMutator<TEntity> Append<TItem>(Expression<Func<TEntity, IList<TItem>>> member, TItem item)
        => AppendCollectionCore(member, item);

    /// <summary>Appends <paramref name="item"/> to an <see cref="ICollection{T}"/> property.</summary>
    public EntityMutator<TEntity> Append<TItem>(Expression<Func<TEntity, ICollection<TItem>>> member, TItem item)
        => AppendCollectionCore(member, item);

    /// <summary>Appends <paramref name="item"/> to a <see cref="HashSet{T}"/> property.</summary>
    public EntityMutator<TEntity> Append<TItem>(Expression<Func<TEntity, HashSet<TItem>>> member, TItem item)
        => AppendCollectionCore(member, item);

    /// <summary>Appends <paramref name="item"/> to an array property.</summary>
    public EntityMutator<TEntity> Append<TItem>(Expression<Func<TEntity, TItem[]>> member, TItem item)
    {
        var chain = ResolveMemberChain(member);
        var leaf = chain[^1];
        if (!leaf.CanRead || leaf.GetSetMethod(nonPublic: true) is null)
            throw new InvalidOperationException($"Property '{typeof(TEntity).Name}.{leaf.Name}' must be readable and writable to append.");

        _operations.Add(entity =>
        {
            var owner = NavigateOwner(entity, chain, createMissing: false);
            if (owner is null)
                throw new InvalidOperationException($"Cannot append to '{leaf.Name}' on '{typeof(TEntity).Name}' because an intermediate member is null.");
            var current = leaf.GetValue(owner) as TItem[];
            if (current is null)
            {
                leaf.SetValue(owner, new[] { item });
                return true;
            }
            var next = new TItem[current.Length + 1];
            Array.Copy(current, next, current.Length);
            next[^1] = item;
            leaf.SetValue(owner, next);
            return true;
        });
        return this;
    }

    /// <summary>Removes <paramref name="item"/> from a <see cref="List{T}"/> property.</summary>
    public EntityMutator<TEntity> RemoveItem<TItem>(Expression<Func<TEntity, List<TItem>>> member, TItem item)
        => RemoveItemCollectionCore(member, item);

    /// <summary>Removes <paramref name="item"/> from an <see cref="IList{T}"/> property.</summary>
    public EntityMutator<TEntity> RemoveItem<TItem>(Expression<Func<TEntity, IList<TItem>>> member, TItem item)
        => RemoveItemCollectionCore(member, item);

    /// <summary>Removes <paramref name="item"/> from an <see cref="ICollection{T}"/> property.</summary>
    public EntityMutator<TEntity> RemoveItem<TItem>(Expression<Func<TEntity, ICollection<TItem>>> member, TItem item)
        => RemoveItemCollectionCore(member, item);

    /// <summary>Removes <paramref name="item"/> from a <see cref="HashSet{T}"/> property.</summary>
    public EntityMutator<TEntity> RemoveItem<TItem>(Expression<Func<TEntity, HashSet<TItem>>> member, TItem item)
        => RemoveItemCollectionCore(member, item);

    /// <summary>Removes the first matching <paramref name="item"/> from an array property.</summary>
    public EntityMutator<TEntity> RemoveItem<TItem>(Expression<Func<TEntity, TItem[]>> member, TItem item)
    {
        var chain = ResolveMemberChain(member);
        var leaf = chain[^1];
        if (!leaf.CanRead || leaf.GetSetMethod(nonPublic: true) is null)
            throw new InvalidOperationException($"Property '{typeof(TEntity).Name}.{leaf.Name}' must be readable and writable to remove items.");

        _operations.Add(entity =>
        {
            var owner = NavigateOwner(entity, chain, createMissing: false);
            if (owner is null) return false;
            if (leaf.GetValue(owner) is not TItem[] current || current.Length == 0) return false;
            var comparer = EqualityComparer<TItem>.Default;
            var index = -1;
            for (var i = 0; i < current.Length; i++)
            {
                if (comparer.Equals(current[i], item))
                {
                    index = i;
                    break;
                }
            }
            if (index < 0) return false;
            var next = new TItem[current.Length - 1];
            if (index > 0) Array.Copy(current, 0, next, 0, index);
            if (index < current.Length - 1) Array.Copy(current, index + 1, next, index, current.Length - index - 1);
            leaf.SetValue(owner, next);
            return true;
        });
        return this;
    }

    private EntityMutator<TEntity> IncCore<TNum>(
        Expression<Func<TEntity, TNum>> member,
        TNum delta,
        Func<TNum, TNum, TNum> add)
    {
        var chain = ResolveMemberChain(member);
        var leaf = chain[^1];
        if (!leaf.CanRead || leaf.GetSetMethod(nonPublic: true) is null)
            throw new InvalidOperationException($"Property '{typeof(TEntity).Name}.{leaf.Name}' must be readable and writable to increment.");

        _operations.Add(entity =>
        {
            var owner = NavigateOwner(entity, chain, createMissing: false);
            if (owner is null)
                throw new InvalidOperationException($"Cannot increment '{leaf.Name}' on '{typeof(TEntity).Name}' because an intermediate member is null.");
            var current = leaf.GetValue(owner) is TNum value ? value : default!;
            leaf.SetValue(owner, add(current, delta));
            return true;
        });
        return this;
    }

    private EntityMutator<TEntity> AppendCollectionCore<TCollection, TItem>(
        Expression<Func<TEntity, TCollection>> member,
        TItem item)
        where TCollection : ICollection<TItem>
    {
        var chain = ResolveMemberChain(member);
        var leaf = chain[^1];
        if (!leaf.CanRead)
            throw new InvalidOperationException($"Property '{typeof(TEntity).Name}.{leaf.Name}' must be readable to append.");

        _operations.Add(entity =>
        {
            var owner = NavigateOwner(entity, chain, createMissing: false);
            if (owner is null)
                throw new InvalidOperationException($"Cannot append to '{leaf.Name}' on '{typeof(TEntity).Name}' because an intermediate member is null.");

            if (leaf.GetValue(owner) is ICollection<TItem> existing)
            {
                if (!existing.IsReadOnly)
                {
                    existing.Add(item);
                    return true;
                }

                if (leaf.GetSetMethod(nonPublic: true) is null)
                    throw new InvalidOperationException($"Property '{typeof(TEntity).Name}.{leaf.Name}' is read-only and cannot be replaced.");

                var copy = CreateCollection<TItem>(leaf.PropertyType, existing);
                copy.Add(item);
                leaf.SetValue(owner, copy);
                return true;
            }

            if (leaf.GetSetMethod(nonPublic: true) is null)
                throw new InvalidOperationException($"Property '{typeof(TEntity).Name}.{leaf.Name}' is null and has no setter.");

            var created = CreateCollection<TItem>(leaf.PropertyType, null);
            created.Add(item);
            leaf.SetValue(owner, created);
            return true;
        });
        return this;
    }

    private EntityMutator<TEntity> RemoveItemCollectionCore<TCollection, TItem>(
        Expression<Func<TEntity, TCollection>> member,
        TItem item)
        where TCollection : ICollection<TItem>
    {
        var chain = ResolveMemberChain(member);
        var leaf = chain[^1];
        if (!leaf.CanRead)
            throw new InvalidOperationException($"Property '{typeof(TEntity).Name}.{leaf.Name}' must be readable to remove items.");

        _operations.Add(entity =>
        {
            var owner = NavigateOwner(entity, chain, createMissing: false);
            if (owner is null) return false;
            if (leaf.GetValue(owner) is not ICollection<TItem> existing) return false;

            if (!existing.IsReadOnly)
            {
                return existing.Remove(item);
            }

            if (leaf.GetSetMethod(nonPublic: true) is null)
                throw new InvalidOperationException($"Property '{typeof(TEntity).Name}.{leaf.Name}' is read-only and cannot be replaced.");

            var copy = CreateCollection<TItem>(leaf.PropertyType, existing);
            var removed = copy.Remove(item);
            if (removed) leaf.SetValue(owner, copy);
            return removed;
        });
        return this;
    }

    private static ICollection<TItem> CreateCollection<TItem>(Type declaredType, IEnumerable<TItem>? seed)
    {
        if (declaredType == typeof(HashSet<TItem>))
            return seed is null ? new HashSet<TItem>() : new HashSet<TItem>(seed);
        return seed is null ? new List<TItem>() : new List<TItem>(seed);
    }

    private static PropertyInfo[] ResolveMemberChain<TValue>(Expression<Func<TEntity, TValue>> member)
    {
        ArgumentNullException.ThrowIfNull(member);
        Expression? body = member.Body;
        if (body is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } unary)
            body = unary.Operand;

        var chain = new List<PropertyInfo>();
        while (body is MemberExpression expr)
        {
            if (expr.Member is not PropertyInfo prop)
                throw new ArgumentException("Member expression must target properties only.", nameof(member));
            chain.Add(prop);
            body = expr.Expression;
        }

        if (chain.Count == 0 || body != member.Parameters[0])
            throw new ArgumentException("Member expression must select a property on the entity parameter.", nameof(member));

        chain.Reverse();

        if (EntityDescriptor.TryFor(typeof(TEntity), out var descriptor) &&
            string.Equals(chain[0].Name, descriptor.Identity.Name, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Identity mutation is not allowed via Mutate.");
        }

        return chain.ToArray();
    }

    private static object? NavigateOwner(TEntity root, PropertyInfo[] chain, bool createMissing)
    {
        object? current = root;
        for (var i = 0; i < chain.Length - 1; i++)
        {
            if (current is null) return null;
            var next = chain[i].GetValue(current);
            if (next is null && createMissing && chain[i].GetSetMethod(nonPublic: true) is not null)
            {
                next = Activator.CreateInstance(chain[i].PropertyType);
                chain[i].SetValue(current, next);
            }
            current = next;
        }
        return current;
    }
}
