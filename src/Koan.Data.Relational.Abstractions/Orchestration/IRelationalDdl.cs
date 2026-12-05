using System.Data.Common;

namespace Koan.Data.Relational.Orchestration;

/// <summary>
/// Provider-owned relational schema contract (Rel §2): describes existing tables at one depth (presence,
/// <see cref="RelationalColumnFamily"/>, nullability, and key membership) and spells table creation and
/// column addition statements.
/// </summary>
public interface IRelationalDdl
{
    /// <summary>
    /// Describes the table as the store holds it, or <see langword="null"/> when the table does not exist.
    /// Never creates the database or table.
    /// </summary>
    Task<RelationalTableShape?> Describe(
        DbConnection connection,
        RelationalTableDefinition table,
        DbTransaction? transaction = null,
        CancellationToken ct = default);

    /// <summary>Statements required to create <paramref name="table"/> (and any backing sequences).</summary>
    IReadOnlyList<SqlStatement> CreateTable(RelationalTableDefinition table);

    /// <summary>Statement required to add a nullable <paramref name="column"/> to <paramref name="table"/>.</summary>
    SqlStatement AddColumn(RelationalTableDefinition table, RelationalColumnDefinition column);
}
