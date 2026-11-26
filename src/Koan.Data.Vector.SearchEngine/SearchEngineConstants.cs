namespace Koan.Data.Vector.SearchEngine;

/// <summary>Shared wire, configuration, and default budget constants for search-engine vector providers.</summary>
public static class SearchEngineConstants
{
    public static class Defaults
    {
        public const string Endpoint = "http://localhost:9200";
        public const int TimeoutSeconds = 30;
        public const int MaxMetadataBytesPerPoint = 1 * 1024 * 1024;
        public const int MaxBatchPoints = 1_024;
        public const int MaxRequestBytes = 16 * 1024 * 1024;
        public const int MaxSearchCandidates = 10_000;
        public const int MaxResponseBytes = 64 * 1024 * 1024;
        public const int MaxAttempts = 3;
        public const int RetryDelayMilliseconds = 50;
    }

    public static class Wire
    {
        public const string Contract = "koan_vector_contract";
        public const string ContractVersion = "1";
        public const string Space = "koan_space";
        public const string Model = "koan_model";
        public const string Metric = "koan_metric";
        public const string Engine = "koan_engine";
        public const string Id = "__koan_id";
        public const string Scope = "__koan_scope";
        public const string Vector = "__koan_vector";
        public const string Metadata = "__koan_metadata";
        public const string Index = "__koan_index";
        public const string Values = "values";
        public const string Exists = "exists";
        public const string Sizes = "sizes";
        public const string Path = "path";
        public const string Value = "value";
    }

    public const string HealthPath = "/_cluster/health";
    public const string Automatic = "auto";
}
