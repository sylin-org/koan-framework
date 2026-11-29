using Koan.Data.Connector.DynamoDb.Tests.Support;
using Koan.Testing;

namespace Koan.Data.Connector.DynamoDb.Tests.Specs.Conformance;

/// <summary>
/// Consumer-level conformance (round-trip, paging, filter agreement with the oracle, partition isolation) for a
/// string-keyed Entity through a real <c>AddKoan()</c> host against the AWS Emulator.
/// </summary>
public sealed class DynamoDbStringKeyConformance(AwsEmulatorFixture fixture)
    : EntityConformanceSpecs<DynamoConformanceNote>
{
    protected override DynamoConformanceNote NewValid() => new()
    {
        Title = "conformance-note",
        Rank = 3,
        Tags = ["alpha", "beta"]
    };

    protected override void Configure(IDictionary<string, string?> settings)
    {
        foreach (var setting in fixture.Settings) settings[setting.Key] = setting.Value;
    }
}
