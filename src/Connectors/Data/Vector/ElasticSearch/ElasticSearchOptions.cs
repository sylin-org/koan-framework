using Koan.Data.Vector.SearchEngine;

namespace Koan.Data.Vector.Connector.ElasticSearch;

/// <summary>Elasticsearch placement, authentication, and bounded-work options.</summary>
public sealed class ElasticSearchOptions : SearchEngineVectorOptions
{
    public const string Section = Infrastructure.Constants.Configuration.Section;
}
