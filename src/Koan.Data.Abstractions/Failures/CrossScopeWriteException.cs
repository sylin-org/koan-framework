namespace Koan.Data.Abstractions.Failures;

/// <summary>
/// A write was refused because the row it would replace belongs to another managed scope (a tenant, a classification):
/// the scope values the operation stamps differ from the stored row's. A refusal is recognised by this type, never by
/// its message.
/// </summary>
public sealed class CrossScopeWriteException : InvalidOperationException
{
    public CrossScopeWriteException(string entity, Exception? innerException = null)
        : base($"Rejected a cross-scope write to '{entity}': the row is owned by a different managed scope. An Entity " +
               "kept apart by a managed scope cannot overwrite another scope's row.", innerException)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entity);
        Entity = entity;
    }

    /// <summary>The Entity whose write was refused.</summary>
    public string Entity { get; }
}
