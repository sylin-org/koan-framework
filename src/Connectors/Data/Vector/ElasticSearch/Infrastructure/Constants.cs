using Koan.Data.Vector.SearchEngine;

namespace Koan.Data.Vector.Connector.ElasticSearch.Infrastructure;

internal static class Constants
{
    internal static class Provider
    {
        internal const string Name = "elasticsearch";
        internal const int Priority = 20;
        internal static readonly string[] Aliases = ["elastic"];
    }

    internal static class Configuration
    {
        internal const string Section = "Koan:Data:ElasticSearch";

        internal static class Keys
        {
            internal const string Endpoint = Section + ":Endpoint";
            internal const string TimeoutSeconds = Section + ":TimeoutSeconds";
            internal const string LegacyConnectionString = Section + ":ConnectionString";
        }
    }

    internal static class Defaults
    {
        internal const int MaxAttempts = SearchEngineConstants.Defaults.MaxAttempts;
        internal const int RetryDelayMilliseconds = SearchEngineConstants.Defaults.RetryDelayMilliseconds;
    }

    internal const string HttpClientName = "elasticsearch";
    internal const string HealthPath = SearchEngineConstants.HealthPath;
    internal const string HealthLog = "data.elasticsearch.health";
}
