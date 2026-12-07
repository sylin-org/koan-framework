namespace Koan.Data.Vector.Connector.Qdrant;

/// <summary>Qdrant placement, authentication, and bounded-work options.</summary>
public sealed class QdrantOptions
{
    public const string Section = Infrastructure.Constants.Configuration.Section;

    /// <summary>Qdrant REST endpoint, or <c>auto</c> for discovery.</summary>
    public string Endpoint { get; set; } = Infrastructure.Constants.Configuration.Automatic;

    /// <summary>Optional Qdrant API key sent through the provider's <c>api-key</c> header.</summary>
    public string? ApiKey { get; set; }

    /// <summary>HTTP timeout applied to one provider request.</summary>
    public int TimeoutSeconds { get; set; } = Infrastructure.Constants.Defaults.TimeoutSeconds;

    /// <summary>Maximum encoded neutral metadata accepted for one point.</summary>
    public int MaxMetadataBytesPerPoint { get; set; } = Infrastructure.Constants.Defaults.MaxMetadataBytesPerPoint;

    /// <summary>Maximum points accepted by one adapter batch operation.</summary>
    public int MaxBatchPoints { get; set; } = Infrastructure.Constants.Defaults.MaxBatchPoints;

    /// <summary>Maximum candidates requested while resolving a stable search cutoff tie or residual.</summary>
    public int MaxSearchCandidates { get; set; } = Infrastructure.Constants.Defaults.MaxSearchCandidates;

    /// <summary>Maximum buffered bytes accepted from one Qdrant response.</summary>
    public int MaxResponseBytes { get; set; } = Infrastructure.Constants.Defaults.MaxResponseBytes;
}
