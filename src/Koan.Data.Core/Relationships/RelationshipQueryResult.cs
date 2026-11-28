using Koan.Data.Abstractions;

namespace Koan.Data.Core.Relationships;

/// <summary>Children grouped by the parent key together with the negotiated execution decision.</summary>
public sealed record RelationshipQueryResult<TEntity, TKey>(
    IReadOnlyDictionary<TKey, IReadOnlyList<TEntity>> ByParent,
    RelationshipExecutionDecision Decision)
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    [System.Text.Json.Serialization.JsonIgnore]
    [System.Runtime.Serialization.IgnoreDataMember]
    public IQueryReadEvidence? ReadEvidence { get; init; }
}

/// <summary>Children grouped by the parent key across distinct parent and child key types.</summary>
public sealed record RelationshipQueryResult<TParentKey, TChild, TChildKey>(
    IReadOnlyDictionary<TParentKey, IReadOnlyList<TChild>> ByParent,
    RelationshipExecutionDecision Decision)
    where TParentKey : notnull
    where TChild : class, IEntity<TChildKey>
    where TChildKey : notnull
{
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    [System.Text.Json.Serialization.JsonIgnore]
    [System.Runtime.Serialization.IgnoreDataMember]
    public IQueryReadEvidence? ReadEvidence { get; init; }
}
