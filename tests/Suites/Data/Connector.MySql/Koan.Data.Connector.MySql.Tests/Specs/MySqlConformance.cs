using System;
using System.Collections.Generic;
using Koan.Data.Relational.TestKit;
using Koan.Testing.Integration;
using MySqlConnector;
using Xunit;

namespace Koan.Data.Connector.MySql.Tests.Specs;

/// <summary>
/// MySQL's record-plane conformance suite: derives Relational's single conformance class and supplies MySQL's routed
/// databases.
/// </summary>
public sealed class MySqlConformance(MySqlFixture fixture, ITestOutputHelper output)
    : RelationalConformance<MySqlFixture>(fixture, output)
{
    private static readonly RelationalFailureSamples MySqlFailures = new(["1062"], ["1062"], ["1213"]);

    protected override IReadOnlyList<string> ConnectorSourcePaths => ["src/Connectors/Data/MySql"];

    protected override RelationalFailureSamples FailureSamples => MySqlFailures;
    protected override IEnumerable<KeyValuePair<string, string?>> RoutedSourceSettings() => new Dictionary<string, string?>
    {
        ["Koan:Data:Sources:conformance_a:Adapter"] = "mysql",
        ["Koan:Data:Sources:conformance_a:ConnectionString"] = ProvisionDatabase("a"),
        ["Koan:Data:Sources:conformance_b:Adapter"] = "mysql",
        ["Koan:Data:Sources:conformance_b:ConnectionString"] = ProvisionDatabase("b"),
    };

    protected override void Point(KoanIntegrationHost.Builder host, int port, string credential)
    {
        var cs = $"Server=127.0.0.1;Port={port};Database=koan;User ID=root;Password={credential};ConnectionTimeout=2";
        host.WithSetting("Koan:Data:Sources:Default:Adapter", "mysql")
            .WithSetting("Koan:Data:Sources:Default:ConnectionString", cs)
            .WithSetting("Koan:Data:MySql:ConnectionString", cs);
    }

    protected override async Task DropReportedIndex(IReadOnlyDictionary<string, object?> report)
    {
        await using var connection = new MySqlConnection(Fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = (string)report["Drop"]!;
        await command.ExecuteNonQueryAsync();
    }

    private string ProvisionDatabase(string slot)
    {
        var database = $"koan_aodb_conf_{slot}_{Guid.CreateVersion7():N}"[..31];
        var adminConnectionString = new MySqlConnectionStringBuilder(Fixture.ConnectionString)
        {
            Database = "mysql",
        }.ConnectionString;

        using var admin = new MySqlConnection(adminConnectionString);
        admin.Open();

        using var command = admin.CreateCommand();
        command.CommandText = $"CREATE DATABASE `{database}`";
        command.ExecuteNonQuery();

        return new MySqlConnectionStringBuilder(Fixture.ConnectionString)
        {
            Database = database,
        }.ConnectionString;
    }
}
