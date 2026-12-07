namespace Koan.Data.Vector.Abstractions.Stores;

/// <summary>Outcome reported natively by an <see cref="IVectorStore{TKey}"/> batch write when the store knows it.</summary>
public enum WriteOutcome
{
    Inserted,
    Updated
}
