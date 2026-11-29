using Koan.Data.AdapterSurface.TestKit;

namespace Koan.Data.Connector.DynamoDb.Tests.Specs;

/// <summary>
/// DynamoDB's AODB conformance suite: the record-plane oracle against the official AWS Emulator. The two
/// routed conformance sources resolve to distinct table prefixes on the same emulator — DynamoDB has one flat
/// table namespace per account and region, so the prefix is the placement. Streaming is not announced, so the
/// provider-bounded cell is held to its fail-closed rejection.
/// </summary>
public sealed class DynamoDbAodbConformanceSpec(AwsEmulatorFixture fixture, ITestOutputHelper output)
    : AodbConformanceSpecsBase<AwsEmulatorFixture>(fixture, output)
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

    private static string Prefix(string slot) => $"koan_aodb_conf_{slot}_{Guid.CreateVersion7():N}";
}
