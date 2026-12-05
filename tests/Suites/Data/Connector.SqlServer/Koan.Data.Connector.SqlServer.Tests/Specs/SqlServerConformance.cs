using System;
using System.Collections.Generic;
using Koan.Data.AdapterSurface.TestKit;
using Koan.Testing.Containers;
using Koan.Testing.Integration;
using Microsoft.Data.SqlClient;
using Xunit;

namespace Koan.Data.Connector.SqlServer.Tests.Specs;

/// <summary>
/// SQL Server's record-plane conformance suite: derives Data's single conformance class and supplies SQL Server's
/// routed databases.
/// </summary>
public sealed class SqlServerConformance(SqlServerFixture fixture, ITestOutputHelper output)
    : DataAdapterConformance<SqlServerFixture>(fixture, output)
{
    protected override IEnumerable<KeyValuePair<string, string?>> RoutedSourceSettings() => new Dictionary<string, string?>
    {
        ["Koan:Data:Sources:conformance_a:Adapter"] = "sqlserver",
        ["Koan:Data:Sources:conformance_a:ConnectionString"] = ProvisionDatabase("a"),
        ["Koan:Data:Sources:conformance_b:Adapter"] = "sqlserver",
        ["Koan:Data:Sources:conformance_b:ConnectionString"] = ProvisionDatabase("b"),
    };

    protected override void Point(KoanIntegrationHost.Builder host, int port, string credential)
    {
        var cs = $"Server=127.0.0.1,{port};Database=master;User Id=sa;Password={credential};TrustServerCertificate=True;Connect Timeout=2";
        host.WithSetting("Koan:Data:Sources:Default:Adapter", "sqlserver")
            .WithSetting("Koan:Data:Sources:Default:ConnectionString", cs)
            .WithSetting("Koan:Data:SqlServer:ConnectionString", cs);
    }

    private string ProvisionDatabase(string slot)
    {
        var dbName = "koan_aodb_conf_" + slot + "_" + Guid.CreateVersion7().ToString("n")[..12];
        var adminCs = new SqlConnectionStringBuilder(Fixture.ConnectionString) { InitialCatalog = "master" }.ConnectionString;
        using (var admin = new SqlConnection(adminCs))
        {
            admin.Open();
            using var cmd = admin.CreateCommand();
            cmd.CommandText = $"IF DB_ID(N'{dbName}') IS NULL CREATE DATABASE [{dbName}]";
            cmd.ExecuteNonQuery();
        }
        return new SqlConnectionStringBuilder(Fixture.ConnectionString) { InitialCatalog = dbName }.ConnectionString;
    }
}
