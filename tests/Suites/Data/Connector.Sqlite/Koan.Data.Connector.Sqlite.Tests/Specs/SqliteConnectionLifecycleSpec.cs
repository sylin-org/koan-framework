using Koan.Data.Relational.TestKit;

namespace Koan.Data.Connector.Sqlite.Tests.Specs;

/// <summary>SQLite's cell of the embedded connection-lifecycle specs: only its provider id and parameter prefix.</summary>
public sealed class SqliteConnectionLifecycleSpec(SqliteFixture fixture, ITestOutputHelper output)
    : EmbeddedConnectionLifecycleSpecs<SqliteFixture>(fixture, output), IClassFixture<SqliteFixture>
{
    protected override string AdapterId => "sqlite";

    protected override string ParameterPrefix => "@";
}
