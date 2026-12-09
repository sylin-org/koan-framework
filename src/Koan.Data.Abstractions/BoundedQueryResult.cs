namespace Koan.Data.Abstractions;

/// <summary>Result of a provider-enforced bounded candidate read.</summary>
public sealed record BoundedQueryResult<TEntity>(
    IReadOnlyList<TEntity> Items,
    int CandidatesExamined,
    bool CandidateLimitExceeded)
{
    /// <summary>
    /// Whether the read applied the window it received (order, seek and take) whole, as on
    /// <see cref="RepositoryQueryResult{TEntity}.WindowApplied"/>. The store reports it; the caller checks it against the
    /// window it sent and never assumes it.
    /// </summary>
    public bool WindowApplied { get; init; }

    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    [System.Text.Json.Serialization.JsonIgnore]
    [System.Runtime.Serialization.IgnoreDataMember]
    public IQueryReadEvidence? ReadEvidence { get; init; }
}
