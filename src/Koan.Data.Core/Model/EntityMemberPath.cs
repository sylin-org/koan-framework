using System.Collections;
using System.Reflection;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Pipeline;

namespace Koan.Data.Core.Model;

/// <summary>
/// A policy-bearing member nested below one of an Entity's own members (SEC-0045 §2): a property of an owned object or
/// of a list or array element, with the field policy its declaration folds to. <see cref="EntityDescriptor"/> folds
/// these once, when it is built; a consumer reads them and never walks the Entity's member types itself.
/// </summary>
internal sealed class EntityMemberPath
{
    private readonly Step[] _steps;

    internal EntityMemberPath(
        EntityMember root,
        bool rootElements,
        IReadOnlyList<(PropertyInfo Property, bool Elements)> through,
        PropertyInfo property,
        FieldPolicy policy,
        string path,
        string columnPath)
    {
        Root = root;
        Property = property;
        Policy = policy;
        Path = path;
        ColumnPath = columnPath;
        var steps = new Step[through.Count + 1];
        steps[0] = new Step(root.Get, root.CanWrite ? root.Set : null, rootElements);
        for (var i = 0; i < through.Count; i++)
        {
            var step = through[i].Property;
            steps[i + 1] = new Step(
                step.GetValue,
                step.GetSetMethod(nonPublic: true) is null ? null : step.SetValue,
                through[i].Elements);
        }

        _steps = steps;
    }

    /// <summary>The Entity's own member the path hangs from.</summary>
    public EntityMember Root { get; }

    /// <summary>The nested property itself.</summary>
    public PropertyInfo Property { get; }

    /// <summary>The nested property's folded sensitivity and wire policy.</summary>
    public FieldPolicy Policy { get; }

    /// <summary>The CLR path from the Entity, <c>[]</c> marking a list element: <c>Address.Street</c>, <c>Contacts[].Email</c>.</summary>
    public string Path { get; }

    /// <summary>The path from the root member's storage column, which binds an encrypted value's associated data.</summary>
    public string ColumnPath { get; }

    public object? Get(object owner) => Property.GetValue(owner);

    public void Set(object owner, object? value) => Property.SetValue(owner, value);

    /// <summary>
    /// The objects in <paramref name="entity"/> that own <see cref="Property"/>. With <paramref name="forWrite"/> each
    /// owned object and collection on the path is copied onto its parent before it is yielded, so a write never reaches
    /// the caller's instance through a shared reference.
    /// </summary>
    public IEnumerable<object> Owners(object entity, bool forWrite) => Walk(entity, 0, forWrite);

    private IEnumerable<object> Walk(object owner, int index, bool forWrite)
    {
        if (index == _steps.Length)
        {
            yield return owner;
            yield break;
        }

        var step = _steps[index];
        var value = step.Get(owner);
        if (value is null) yield break;

        if (!step.Elements)
        {
            if (forWrite)
            {
                value = EntityCloner.ShallowClone(value);
                Assign(step, owner, value);
            }

            foreach (var inner in Walk(value, index + 1, forWrite)) yield return inner;
            yield break;
        }

        IList list;
        if (forWrite)
        {
            list = CopyList(value);
            Assign(step, owner, list);
        }
        else
        {
            list = value as IList ?? throw Unreachable(value);
        }

        for (var i = 0; i < list.Count; i++)
        {
            var item = list[i];
            if (item is null) continue;
            if (forWrite)
            {
                item = EntityCloner.ShallowClone(item);
                list[i] = item;
            }

            foreach (var inner in Walk(item, index + 1, forWrite)) yield return inner;
        }
    }

    private void Assign(Step step, object owner, object value)
        => (step.Set ?? throw new InvalidOperationException(
            $"Classified member '{Path}' cannot be protected: a member on its path has no setter."))(owner, value);

    // A copy the write transform may change element by element: an array clones; a list with a parameterless constructor
    // is rebuilt. Any other shape refuses, so a classified value is never written in the clear.
    private IList CopyList(object value)
    {
        if (value is Array array) return (IList)array.Clone();
        if (value is IList { IsReadOnly: false, IsFixedSize: false } list
            && value.GetType().GetConstructor(Type.EmptyTypes) is not null
            && Activator.CreateInstance(value.GetType()) is IList copy)
        {
            foreach (var item in list) copy.Add(item);
            return copy;
        }

        throw Unreachable(value);
    }

    private NotSupportedException Unreachable(object value)
        => new($"Classified member '{Path}' is held in a '{value.GetType().Name}', which encryption at rest cannot reach " +
               "element by element. Declare the collection as an array or a List<T> (SEC-0045).");

    private readonly record struct Step(Func<object, object?> Get, Action<object, object?>? Set, bool Elements);
}
