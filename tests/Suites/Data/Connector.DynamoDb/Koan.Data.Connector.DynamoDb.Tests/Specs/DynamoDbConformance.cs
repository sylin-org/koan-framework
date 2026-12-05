using System;
using System.Collections.Generic;
using Koan.Data.AdapterSurface.TestKit;
using Koan.Testing.Containers;
using Koan.Testing.Integration;
using Xunit;

namespace Koan.Data.Connector.DynamoDb.Tests.Specs;

/// <summary>
/// DynamoDB's record-plane conformance suite: derives Data's single conformance class and supplies DynamoDB's routed
/// table prefixes.
/// </summary>
public sealed class DynamoDbConformance(AwsEmulatorFixture fixture, ITestOutputHelper output)
    : DataAdapterConformance<AwsEmulatorFixture>(fixture, output)
{
    protected override IEnumerable<KeyValuePair<string, string?>> RoutedSourceSettings() =>
        new Dictionary<string, string?>
        {
            ["Koan:Data:Sources:conformance_a:Adapter"] = "dynamodb",
            ["Koan:Data:Sources:conformance_a:ConnectionString"] = Fixture.ConnectionString,
            ["Koan:Data:Sources:conformance_a:DynamoDb:TablePrefix"] = Prefix("a"),
            ["Koan:Data:Sources:conformance_b:Adapter"] = "dynamodb",
            ["Koan:Data:Sources:conformance_b:ConnectionString"] = Fixture.ConnectionString,
            ["Koan:Data:Sources:conformance_b:DynamoDb:TablePrefix"] = Prefix("b"),
        };

    protected override void Point(KoanIntegrationHost.Builder host, int port, string credential)
    {
        var cs = $"Endpoint=http://127.0.0.1:{port};AccessKey=koan;SecretKey={credential};Region=us-east-1";
        host.WithSetting("Koan:Data:Sources:Default:Adapter", "dynamodb")
            .WithSetting("Koan:Data:Sources:Default:ConnectionString", cs)
            .WithSetting("Koan:Data:DynamoDb:ConnectionString", cs);
    }

    private static string Prefix(string slot) => $"koan_aodb_conf_{slot}_{Guid.CreateVersion7():N}";
}
