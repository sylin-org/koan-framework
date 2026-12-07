
namespace Koan.Data.Vector.Connector.RedisVector;

/// <summary>Bounded-work options for Redis Search vector operations.</summary>
public sealed class RedisVectorOptions
{
    public const string Section = Infrastructure.Constants.Configuration.Section;

    /// <summary>Maximum UTF-8 bytes accepted for one neutral metadata object.</summary>
    public int MaxMetadataBytesPerPoint { get; set; } = Infrastructure.Constants.Defaults.MaxMetadataBytesPerPoint;

    /// <summary>Maximum points accepted by one adapter batch operation and one clear page.</summary>
    public int MaxBatchPoints { get; set; } = Infrastructure.Constants.Defaults.MaxBatchPoints;

    /// <summary>Maximum rows requested by one exact vector search.</summary>
    public int MaxSearchCandidates { get; set; } = Infrastructure.Constants.Defaults.MaxSearchCandidates;
}
