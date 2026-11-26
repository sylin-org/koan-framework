using Koan.Data.Vector.SearchEngine;

namespace Koan.Data.Vector.Connector.OpenSearch;

/// <summary>OpenSearch placement, authentication, and bounded-work options.</summary>
public sealed class OpenSearchOptions : SearchEngineVectorOptions
{
    public const string Section = Infrastructure.Constants.Configuration.Section;
}
