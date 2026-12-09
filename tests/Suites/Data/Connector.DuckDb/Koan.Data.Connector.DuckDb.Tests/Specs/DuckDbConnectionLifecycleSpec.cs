using Koan.Data.Relational.TestKit;

namespace Koan.Data.Connector.DuckDb.Tests.Specs;

/// <summary>DuckDB's cell of the embedded connection-lifecycle specs: only its provider id and parameter prefix.</summary>
public sealed class DuckDBConnectionLifecycleSpec(DuckDbFixture fixture, ITestOutputHelper output)
    : EmbeddedConnectionLifecycleSpecs<DuckDbFixture>(fixture, output)
{
    protected override string AdapterId => "duckdb";

    protected override string ParameterPrefix => "$";
}
