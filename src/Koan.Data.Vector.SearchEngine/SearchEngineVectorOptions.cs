using Koan.Core.Adapters;
using Koan.Data.Adapters.Configuration;

namespace Koan.Data.Vector.SearchEngine;

/// <summary>Shared placement, authentication, and bounded-work options for search-engine vector providers.</summary>
public class SearchEngineVectorOptions : IAdapterOptions
{
    public string Endpoint { get; set; } = SearchEngineConstants.Defaults.Endpoint;
    public string? ApiKey { get; set; }
    public string? Username { get; set; }
    public string? Password { get; set; }
    public int TimeoutSeconds { get; set; } = SearchEngineConstants.Defaults.TimeoutSeconds;
    public int MaxMetadataBytesPerPoint { get; set; } = SearchEngineConstants.Defaults.MaxMetadataBytesPerPoint;
    public int MaxBatchPoints { get; set; } = SearchEngineConstants.Defaults.MaxBatchPoints;
    public int MaxRequestBytes { get; set; } = SearchEngineConstants.Defaults.MaxRequestBytes;
    public int MaxSearchCandidates { get; set; } = SearchEngineConstants.Defaults.MaxSearchCandidates;
    public int MaxResponseBytes { get; set; } = SearchEngineConstants.Defaults.MaxResponseBytes;
    public IAdapterReadinessConfiguration Readiness { get; set; } = new AdapterReadinessConfiguration();
}
