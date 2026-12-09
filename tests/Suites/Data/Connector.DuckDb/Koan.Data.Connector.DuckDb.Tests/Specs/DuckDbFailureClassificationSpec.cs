using DuckDB.NET.Data;
using Koan.Core.Failures;
using Koan.Data.Abstractions.Failures;

namespace Koan.Data.Connector.DuckDb.Tests.Specs;

/// <summary>
/// R7 residual and R4: DuckDB reports one `Constraint` error type for every constraint kind, so the provider reads the
/// kind the driver names and only a key or unique violation is a UniqueConflict; a missing-store error is the connector's
/// I/O error for an absent file, never a driver failure.
/// </summary>
public sealed class DuckDbFailureClassificationSpec
{
    [Theory]
    [InlineData("INSERT INTO t VALUES (1, 'a', 1)", true)]
    [InlineData("INSERT INTO t VALUES (2, 'a', 1)", true)]
    [InlineData("INSERT INTO t VALUES (2, NULL, 1)", false)]
    [InlineData("INSERT INTO t VALUES (2, 'b', -1)", false)]
    [InlineData("INSERT INTO c VALUES (1, 99)", false)]
    public void A_constraint_is_a_unique_conflict_only_when_it_is_a_key_or_unique_violation(string statement, bool unique)
    {
        using var connection = new DuckDBConnection("Data Source=:memory:");
        connection.Open();
        Run(connection, "CREATE TABLE t (id INTEGER PRIMARY KEY, name VARCHAR NOT NULL UNIQUE, n INTEGER CHECK (n > 0))");
        Run(connection, "CREATE TABLE c (id INTEGER, t_id INTEGER REFERENCES t(id))");
        Run(connection, "INSERT INTO t VALUES (1, 'a', 1)");

        var error = Assert.Throws<DuckDBException>(() => Run(connection, statement));

        var meaning = DuckDbProvider.FailureMapping.Classify(error, out _);
        meaning.Kind.Should().Be(AdapterFailureKind.Conflict);
        Equals(meaning.FamilyKind, DataFailureKind.UniqueConflict).Should().Be(unique);
    }

    [Fact]
    public void A_missing_store_is_an_absent_file_and_not_a_driver_failure()
    {
        using var connection = new DuckDBConnection("Data Source=:memory:");
        connection.Open();
        var syntax = Assert.Throws<DuckDBException>(() => Run(connection, "SELEC 1"));
        new DuckDbProvider().IsMissingStoreError(syntax).Should().BeFalse();

        new DuckDbProvider().IsMissingStoreError(new FileNotFoundException("absent")).Should().BeTrue();
    }

    private static void Run(DuckDBConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
