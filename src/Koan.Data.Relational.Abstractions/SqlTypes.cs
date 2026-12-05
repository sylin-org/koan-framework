namespace Koan.Data.Relational;

/// <summary>A pre-quoted relational identifier emitted by an <see cref="IRelationalDialect"/>.</summary>
public readonly record struct SqlName(string Quoted)
{
    public override string ToString() => Quoted;
}

/// <summary>A SQL value expression handed to a dialect helper (column read, cast, or JSON path expression).</summary>
public readonly record struct SqlOperand(string Sql)
{
    public override string ToString() => Sql;
}

/// <summary>A parameterized SQL predicate fragment emitted by <c>SqlFilterSpelling</c> (Rel §5).</summary>
public readonly record struct SqlFragment(string Sql)
{
    public override string ToString() => Sql;
}

/// <summary>A complete SQL DDL or DML statement built by a dialect or statement compiler.</summary>
public readonly record struct SqlStatement(string Text)
{
    public override string ToString() => Text;
}

/// <summary>A physical column name within a relational table.</summary>
public readonly record struct ColumnName(string Value)
{
    public override string ToString() => Value;
}

/// <summary>How a store limits and pages SELECT queries (Rel §2).</summary>
public enum SelectShape
{
    /// <summary><c>LIMIT n [OFFSET k]</c> (PostgreSQL, CockroachDB, SQLite, DuckDB, MySQL).</summary>
    Limit = 0,

    /// <summary><c>SELECT TOP (n)</c> and <c>OFFSET k ROWS FETCH NEXT n ROWS ONLY</c> (SQL Server).</summary>
    Top = 1,

    /// <summary><c>ROWS n</c> and <c>ROWS a TO b</c> (Firebird).</summary>
    Rows = 2
}

/// <summary>How a store expresses an atomic single-row upsert (Rel §2).</summary>
public enum UpsertShape
{
    /// <summary><c>INSERT ... ON CONFLICT (...) DO UPDATE SET ...</c> (SQLite, DuckDB, PostgreSQL, CockroachDB).</summary>
    OnConflict = 0,

    /// <summary><c>INSERT ... ON DUPLICATE KEY UPDATE ...</c> (MySQL).</summary>
    OnDuplicateKey = 1,

    /// <summary><c>UPDATE OR INSERT INTO ... VALUES (...) MATCHING (...)</c> (Firebird).</summary>
    UpdateOrInsertMatching = 2,

    /// <summary>Conditional <c>UPDATE</c>, then <c>INSERT</c> on 0 affected rows with unique-conflict retry (SQL Server).</summary>
    UpdateThenInsert = 3
}

/// <summary>How a store returns generated identity or mutation outcomes from INSERT/UPSERT (Rel §2).</summary>
public enum ReturnShape
{
    /// <summary><c>RETURNING ...</c> appended to the statement (SQLite, DuckDB, PostgreSQL, CockroachDB, Firebird).</summary>
    ReturningTail = 0,

    /// <summary><c>OUTPUT INSERTED....</c> placed before <c>VALUES</c> (SQL Server).</summary>
    OutputBeforeValues = 1,

    /// <summary><c>SELECT LAST_INSERT_ID()</c> following the statement (MySQL).</summary>
    LastInsertId = 2
}
