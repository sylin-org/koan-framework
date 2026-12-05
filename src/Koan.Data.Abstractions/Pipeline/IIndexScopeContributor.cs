namespace Koan.Data.Abstractions.Pipeline;

/// <summary>
/// Contributes leading scope members to index declarations (data §7), ordered deterministically by
/// <see cref="Order"/> then <see cref="Id"/>.
/// </summary>
public interface IIndexScopeContributor
{
    int Order => 0;
    string Id { get; }

    /// <summary>
    /// Stored member names placed ahead of the index's declared members, or empty when none apply.
    /// </summary>
    IReadOnlyList<string> LeadingFields(Type entityType, bool isUniqueIndex);
}
