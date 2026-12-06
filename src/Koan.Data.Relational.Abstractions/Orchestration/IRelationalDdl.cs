using System.Data.Common;
using Koan.Data.Abstractions.Naming;

namespace Koan.Data.Relational.Orchestration;

/// <summary>
/// Provider-owned relational schema contract (Rel §2): describes existing tables at one depth (presence,
/// <see cref="RelationalColumnFamily"/>, nullability, key membership, and existing indexes) and spells table
/// creation, column addition, and index DDL statements.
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

    /// <summary>Provider-quoted table reference for <paramref name="table"/>.</summary>
    string QualifyTable(RelationalTableDefinition table);

    /// <summary>Statements required to create <paramref name="table"/> (and any backing sequences).</summary>
    IReadOnlyList<SqlStatement> CreateTable(RelationalTableDefinition table);

    /// <summary>Statement required to add a nullable <paramref name="column"/> to <paramref name="table"/>.</summary>
    SqlStatement AddColumn(RelationalTableDefinition table, RelationalColumnDefinition column);

    /// <summary>Statement required to create <paramref name="index"/> on <paramref name="table"/>.</summary>
    SqlStatement CreateIndex(RelationalTableDefinition table, RelationalIndexDefinition index);

    /// <summary>Statement required to drop <paramref name="index"/> from <paramref name="table"/>.</summary>
    SqlStatement DropIndex(RelationalTableDefinition table, IndexName index);
}
