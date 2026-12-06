namespace Koan.Data.Relational.Npgsql.Runtime;

/// <summary>
/// PostgreSQL native insert-vs-update mutation outcome clause (<see cref="IRelationalMutationOutcome"/>, Rel §2, §4).
/// </summary>
public static class NpgsqlXmaxOutcome
{
    public const string Clause = "(xmax = 0)";
}
