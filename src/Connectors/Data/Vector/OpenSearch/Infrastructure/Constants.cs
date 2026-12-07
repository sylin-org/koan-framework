using Koan.Data.Vector.SearchEngine;

namespace Koan.Data.Vector.Connector.OpenSearch.Infrastructure;

internal static class Constants
{
    internal static class Provider
    {
        internal const string Name = "opensearch";
        internal const int Priority = 20;
        internal static readonly string[] Aliases = ["open-search", "os"];
    }

    internal static class Configuration
    {
        internal const string Section = "Koan:Data:OpenSearch";

        internal static class Keys
        {
            internal const string Endpoint = Section + ":Endpoint";
            internal const string TimeoutSeconds = Section + ":TimeoutSeconds";
            internal const string LegacyConnectionString = Section + ":ConnectionString";
        }
    }

    internal const string HealthPath = SearchEngineConstants.HealthPath;
}
