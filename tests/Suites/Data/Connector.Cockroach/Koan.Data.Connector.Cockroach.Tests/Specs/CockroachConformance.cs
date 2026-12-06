using System;
using System.Collections.Generic;
using Koan.Data.Relational.TestKit;
using Koan.Testing.Containers;
using Koan.Testing.Integration;
using Npgsql;
using Xunit;

namespace Koan.Data.Connector.Cockroach.Tests.Specs;

/// <summary>
/// CockroachDB's record-plane conformance suite: derives Relational's single conformance class and supplies
/// CockroachDB's routed databases.
/// </summary>
public sealed class CockroachConformance(CockroachFixture fixture, ITestOutputHelper output)
    : RelationalConformance<CockroachFixture>(fixture, output)
{
    private static readonly RelationalFailureSamples CockroachFailures = new(["23505"], ["23505"], ["40001", "40P01"]);

    protected override IReadOnlyList<string> ConnectorSourcePaths =>
        ["src/Connectors/Data/Cockroach", "src/Koan.Data.Relational.Npgsql"];

    protected override RelationalFailureSamples FailureSamples => CockroachFailures;

    protected override async Task DropReportedIndex(IReadOnlyDictionary<string, object?> report)
    {
        await using var connection = new NpgsqlConnection(Fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = (string)report["Drop"]!;
        await command.ExecuteNonQueryAsync();
    }
    protected override IEnumerable<KeyValuePair<string, string?>> RoutedSourceSettings() => new Dictionary<string, string?>
    {
        ["Koan:Data:Sources:conformance_a:Adapter"] = "cockroach",
        ["Koan:Data:Sources:conformance_a:ConnectionString"] = ProvisionDatabase("a"),
        ["Koan:Data:Sources:conformance_b:Adapter"] = "cockroach",
        ["Koan:Data:Sources:conformance_b:ConnectionString"] = ProvisionDatabase("b"),
    };

    protected override void Point(KoanIntegrationHost.Builder host, int port, string credential)
    {
        var cs = $"Host=127.0.0.1;Port={port};Database=defaultdb;Username=root;Password={credential};SSL Mode=Disable;Timeout=2;CommandTimeout=2";
        host.WithSetting("Koan:Data:Sources:Default:Adapter", "cockroach")
            .WithSetting("Koan:Data:Sources:Default:ConnectionString", cs)
            .WithSetting("Koan:Data:Cockroach:ConnectionString", cs);
    }

    private string ProvisionDatabase(string slot)
    {
        var dbName = "koan_aodb_conf_" + slot + "_" + Guid.CreateVersion7().ToString("n")[..12];
        using (var admin = new NpgsqlConnection(Fixture.ConnectionString))
        {
            admin.Open();
            using var cmd = admin.CreateCommand();
            cmd.CommandText = $"CREATE DATABASE \"{dbName}\"";
            cmd.ExecuteNonQuery();
        }
        return new NpgsqlConnectionStringBuilder(Fixture.ConnectionString) { Database = dbName }.ConnectionString;
    }
}
