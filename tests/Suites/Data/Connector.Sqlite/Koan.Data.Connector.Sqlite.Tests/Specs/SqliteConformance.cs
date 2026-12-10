using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Koan.Data.Relational.TestKit;
using Koan.Testing.Containers;
using Koan.Testing.Integration;
using Microsoft.Data.Sqlite;
using Xunit;
using Koan.Testing.Shared;

namespace Koan.Data.Connector.Sqlite.Tests.Specs;

/// <summary>
/// SQLite's record-plane conformance suite: derives Relational's single conformance class and supplies SQLite's
/// routed database files and index-drop hook.
/// </summary>
public sealed class SqliteConformance(SqliteFixture fixture, ITestOutputHelper output)
    : RelationalConformance<SqliteFixture>(fixture, output), IClassFixture<SqliteFixture>, IDisposable
{
    private readonly KoanTestFolder _conf = new("koan-conf");

    public void Dispose() => _conf.Dispose();

    private static readonly RelationalFailureSamples SqliteFailures = new(["1555"], ["2067"], ["5", "6"]);

    protected override IReadOnlyList<string> ConnectorSourcePaths => ["src/Connectors/Data/Sqlite"];

    protected override RelationalFailureSamples FailureSamples => SqliteFailures;
    protected override IEnumerable<KeyValuePair<string, string?>> RoutedSourceSettings() => new Dictionary<string, string?>
    {
        ["Koan:Data:Sources:conformance_a:Adapter"] = "sqlite",
        ["Koan:Data:Sources:conformance_a:ConnectionString"] = ConformanceFile("a"),
        ["Koan:Data:Sources:conformance_b:Adapter"] = "sqlite",
        ["Koan:Data:Sources:conformance_b:ConnectionString"] = ConformanceFile("b"),
    };

    protected override void Point(KoanIntegrationHost.Builder host, int port, string credential)
        => host.WithSettings(Fixture.SettingsForBoot());

    protected override void PointUnreachable(KoanIntegrationHost.Builder host, int port, string credential)
        => host.WithSettings(new Dictionary<string, string?>
        {
            ["Koan:Environment"] = "Test",
            ["Koan:Data:Sources:Default:Adapter"] = "sqlite",
            ["Koan:Data:Sqlite:ConnectionString"] = $"Data Source={Path.Combine(UnreachableAnchorFile(), $"p-{port}.db")}",
        });

    private string UnreachableAnchorFile()
    {
        var dir = _conf.Path;
        Directory.CreateDirectory(dir);
        var anchor = Path.Combine(dir, "sqlite-unreachable-anchor.txt");
        if (!File.Exists(anchor)) File.WriteAllText(anchor, "anchor");
        return anchor;
    }

    protected override async Task DropReportedIndex(IReadOnlyDictionary<string, object?> report)
    {
        await using var connection = new SqliteConnection(Fixture.ConnectionString);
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
