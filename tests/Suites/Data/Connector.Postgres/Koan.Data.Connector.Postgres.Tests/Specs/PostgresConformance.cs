using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Koan.Data.AdapterSurface.TestKit;
using Koan.Testing.Containers;
using Koan.Testing.Integration;
using Npgsql;
using Xunit;

namespace Koan.Data.Connector.Postgres.Tests.Specs;

/// <summary>
/// PostgreSQL's record-plane conformance suite: derives Data's single conformance class and supplies Postgres's routed
/// databases and unique-index drop hook.
/// </summary>
public sealed class PostgresConformance(PostgresFixture fixture, ITestOutputHelper output)
    : DataAdapterConformance<PostgresFixture>(fixture, output)
{
    protected override IEnumerable<KeyValuePair<string, string?>> RoutedSourceSettings() => new Dictionary<string, string?>
    {
        ["Koan:Data:Sources:conformance_a:Adapter"] = "postgres",
        ["Koan:Data:Sources:conformance_a:ConnectionString"] = ProvisionDatabase("a"),
        ["Koan:Data:Sources:conformance_b:Adapter"] = "postgres",
        ["Koan:Data:Sources:conformance_b:ConnectionString"] = ProvisionDatabase("b"),
    };

    protected override void Point(KoanIntegrationHost.Builder host, int port, string credential)
    {
        var cs = $"Host=127.0.0.1;Port={port};Database=koan;Username=koan;Password={credential};Timeout=2;CommandTimeout=2";
        host.WithSetting("Koan:Data:Sources:Default:Adapter", "postgres")
            .WithSetting("Koan:Data:Sources:Default:ConnectionString", cs)
            .WithSetting("Koan:Data:Postgres:ConnectionString", cs);
    }

    protected override async Task DropReportedIndex(IReadOnlyDictionary<string, object?> report)
    {
        await using var connection = new NpgsqlConnection(Fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = (string)report["Drop"]!;
        await command.ExecuteNonQueryAsync();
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
