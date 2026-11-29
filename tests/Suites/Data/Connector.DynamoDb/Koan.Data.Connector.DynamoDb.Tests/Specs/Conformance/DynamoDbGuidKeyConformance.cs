using Koan.Data.Connector.DynamoDb.Tests.Support;
using Koan.Testing;

namespace Koan.Data.Connector.DynamoDb.Tests.Specs.Conformance;

/// <summary>
/// Consumer-level conformance for a non-string key: a Guid identity must round-trip through the item's string
/// partition key without drift, page exactly, and stay partition-isolated.
/// </summary>
public sealed class DynamoDbGuidKeyConformance(AwsEmulatorFixture fixture)
    : EntityConformanceSpecs<DynamoConformanceTicket, Guid>
{
    protected override DynamoConformanceTicket NewValid() => new()
    {
        Label = "conformance-ticket",
        OpenedAt = new DateTimeOffset(2026, 11, 28, 9, 30, 0, TimeSpan.FromHours(-3))
    };

    protected override void Configure(IDictionary<string, string?> settings)
    {
        foreach (var setting in fixture.Settings) settings[setting.Key] = setting.Value;
    }
}
