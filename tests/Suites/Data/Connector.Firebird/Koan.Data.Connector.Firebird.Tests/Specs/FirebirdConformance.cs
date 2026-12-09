using System;
using System.Collections.Generic;
using FirebirdSql.Data.FirebirdClient;
using Koan.Data.Relational.TestKit;
using Koan.Testing.Integration;
using Xunit;

namespace Koan.Data.Connector.Firebird.Tests.Specs;

/// <summary>
/// Firebird's record-plane conformance suite: derives Relational's single conformance class and supplies Firebird's
/// routed database files.
/// </summary>
public sealed class FirebirdConformance(FirebirdFixture fixture, ITestOutputHelper output)
    : RelationalConformance<FirebirdFixture>(fixture, output)
{
    private static readonly RelationalFailureSamples FirebirdFailures = new(["335544665"], ["335544349"], ["335544336"]);

    protected override IReadOnlyList<string> ConnectorSourcePaths => ["src/Connectors/Data/Firebird"];

    protected override RelationalFailureSamples FailureSamples => FirebirdFailures;

    protected override string ScalarOne => "SELECT 1 FROM RDB$DATABASE";

    protected override async Task DropReportedIndex(IReadOnlyDictionary<string, object?> report)
    {
        FirebirdConnector.ClearPool(Fixture.ConnectionString);
        await using var connection = new FbConnection(Fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = (string)report["Drop"]!;
        await command.ExecuteNonQueryAsync();
    }
    protected override IEnumerable<KeyValuePair<string, string?>> RoutedSourceSettings() =>
        new Dictionary<string, string?>
        {
            ["Koan:Data:Sources:conformance_a:Adapter"] = "firebird",
            ["Koan:Data:Sources:conformance_a:ConnectionString"] = ProvisionDatabase("a"),
            ["Koan:Data:Sources:conformance_b:Adapter"] = "firebird",
            ["Koan:Data:Sources:conformance_b:ConnectionString"] = ProvisionDatabase("b"),
        };

    protected override void Point(KoanIntegrationHost.Builder host, int port, string credential)
    {
        var cs = $"DataSource=127.0.0.1;Port={port};Database=/var/lib/firebird/data/koan.fdb;User=SYSDBA;Password={credential};Connection timeout=3";
        host.WithSetting("Koan:Data:Sources:Default:Adapter", "firebird")
            .WithSetting("Koan:Data:Sources:Default:ConnectionString", cs)
            .WithSetting("Koan:Data:Firebird:ConnectionString", cs);
    }

    private string ProvisionDatabase(string slot)
    {
        var database = $"/var/lib/firebird/data/koan_conf_{slot}_{Guid.CreateVersion7():N}.fdb";
        var builder = new FbConnectionStringBuilder(Fixture.ConnectionString) { Database = database };
        FbConnection.CreateDatabase(builder.ConnectionString, pageSize: 16384, forcedWrites: true, overwrite: false);
        return builder.ConnectionString;
    }
}
