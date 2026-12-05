using System;
using System.Collections.Generic;
using Koan.Data.AdapterSurface.TestKit;
using Koan.Testing.Containers;
using Koan.Testing.Integration;
using Npgsql;
using Xunit;

namespace Koan.Data.Connector.Cockroach.Tests.Specs;

/// <summary>
/// CockroachDB's record-plane conformance suite: derives Data's single conformance class and supplies CockroachDB's
/// routed databases.
/// </summary>
public sealed class CockroachConformance(CockroachFixture fixture, ITestOutputHelper output)
    : DataAdapterConformance<CockroachFixture>(fixture, output)
{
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
