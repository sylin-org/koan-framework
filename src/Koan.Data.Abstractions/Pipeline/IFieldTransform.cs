using Koan.Core.Scope;

namespace Koan.Data.Abstractions.Pipeline;

public readonly record struct FieldTransformContext(IReadOnlyList<ScopeBinding> ScopeBindings)
{
    public static FieldTransformContext Empty => new(Array.Empty<ScopeBinding>());
}

/// <summary>
/// A round-trip stored-field transform. Data applies writes to a clone and reverses materialized values before they
/// leave its semantic boundary.
/// </summary>
public interface IFieldTransform
{
    void ApplyOnWrite(object entity);

    void ApplyOnRead(object entity);

    void ApplyOnWrite(object entity, in FieldTransformContext context) => ApplyOnWrite(entity);

    void ApplyOnRead(object entity, in FieldTransformContext context) => ApplyOnRead(entity);
}
