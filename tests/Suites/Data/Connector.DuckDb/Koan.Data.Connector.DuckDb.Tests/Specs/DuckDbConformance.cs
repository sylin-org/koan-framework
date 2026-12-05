using System;
using System.Collections.Generic;
using System.IO;
using Koan.Data.Relational.TestKit;
using Koan.Testing.Containers;
using Koan.Testing.Integration;
using Xunit;

namespace Koan.Data.Connector.DuckDb.Tests.Specs;

/// <summary>
/// DuckDB's record-plane conformance suite: derives Relational's single conformance class over DuckDB's temp-file stores.
/// </summary>
public sealed class DuckDbConformance(DuckDbFixture fixture, ITestOutputHelper output)
    : RelationalConformance<DuckDbFixture>(fixture, output)
{
    private static readonly RelationalFailureSamples DuckDbFailures = new(["Constraint"], ["Constraint"], ["Transaction"]);

    protected override IReadOnlyList<string> ConnectorSourcePaths => ["src/Connectors/Data/DuckDb"];

    protected override RelationalFailureSamples FailureSamples => DuckDbFailures;
    protected override IEnumerable<KeyValuePair<string, string?>> RoutedSourceSettings() => new Dictionary<string, string?>
    {
        ["Koan:Data:Sources:conformance_a:Adapter"] = "duckdb",
        ["Koan:Data:Sources:conformance_a:ConnectionString"] = ConformanceFile("a"),
        ["Koan:Data:Sources:conformance_b:Adapter"] = "duckdb",
        ["Koan:Data:Sources:conformance_b:ConnectionString"] = ConformanceFile("b"),
    };

    protected override void Point(KoanIntegrationHost.Builder host, int port, string credential)
        => host.WithSettings(Fixture.SettingsForBoot());

    private static string ConformanceFile(string slot)
    {
        var dir = Path.Combine(Path.GetTempPath(), "koan-aodb-conf");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, Guid.CreateVersion7().ToString("n") + "-" + slot + ".db");
        return $"Data Source={file}";
    }
}
