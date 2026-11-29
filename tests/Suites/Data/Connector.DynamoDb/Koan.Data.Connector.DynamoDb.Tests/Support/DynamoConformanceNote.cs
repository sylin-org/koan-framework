namespace Koan.Data.Connector.DynamoDb.Tests.Support;

/// <summary>A string-keyed Entity for the consumer-level conformance battery.</summary>
public sealed class DynamoConformanceNote : Entity
{
    public string Title { get; set; } = string.Empty;
    public int Rank { get; set; }
    public List<string> Tags { get; set; } = [];
}
