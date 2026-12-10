using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using DuckDB.NET.Data;
using Koan.Data.Relational.TestKit;
using Koan.Testing.Containers;
using Koan.Testing.Integration;
using Xunit;
using Koan.Testing.Shared;

namespace Koan.Data.Connector.DuckDb.Tests.Specs;

/// <summary>
/// DuckDB's record-plane conformance suite: derives Relational's single conformance class over DuckDB's temp-file stores.
/// </summary>
public sealed class DuckDbConformance(DuckDbFixture fixture, ITestOutputHelper output)
    : RelationalConformance<DuckDbFixture>(fixture, output), IDisposable
{
    private readonly KoanTestFolder _conf = new("koan-conf");

    public void Dispose() => _conf.Dispose();

    private static readonly RelationalFailureSamples DuckDbFailures = new(["Constraint:unique"], ["Constraint:unique"], ["Transaction"]);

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

    protected override void PointUnreachable(KoanIntegrationHost.Builder host, int port, string credential)
        => host.WithSettings(new Dictionary<string, string?>
        {
            ["Koan:Environment"] = "Test",
            ["Koan:Data:Sources:Default:Adapter"] = "duckdb",
            ["Koan:Data:DuckDb:ConnectionString"] = $"Data Source={Path.Combine(UnreachableAnchorFile(), $"p-{port}.duckdb")}",
        });

    private string UnreachableAnchorFile()
    {
        var dir = _conf.Path;
        Directory.CreateDirectory(dir);
        var anchor = Path.Combine(dir, "duckdb-unreachable-anchor.txt");
        if (!File.Exists(anchor)) File.WriteAllText(anchor, "anchor");
        return anchor;
    }

    protected override async Task DropReportedIndex(IReadOnlyDictionary<string, object?> report)
    {
        await using var connection = new DuckDBConnection(Fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = (string)report["Drop"]!;
        await command.ExecuteNonQueryAsync();
    }

    private string ConformanceFile(string slot)
    {
        var dir = _conf.Path;
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, Guid.CreateVersion7().ToString("n") + "-" + slot + ".db");
        return $"Data Source={file}";
    }
}
