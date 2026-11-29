namespace Koan.Data.Connector.DynamoDb.Tests.Support;

/// <summary>A Guid-keyed Entity: the partition key is the identity's invariant "D" form.</summary>
public sealed class DynamoConformanceTicket : Entity<Guid>
{
    public string Label { get; set; } = string.Empty;
    public DateTimeOffset OpenedAt { get; set; }
}
