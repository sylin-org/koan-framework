using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.SearchEngine;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Koan.Data.Vector.Connector.OpenSearch;

public sealed class OpenSearchHealthContributor(
    IHttpClientFactory http,
    IOptions<OpenSearchOptions> options,
    OpenSearchVectorAdapterFactory factory,
    IVectorAdapterParticipation participation,
    ILogger<OpenSearchHealthContributor>? logger = null)
    : SearchEngineHealthContributorBase<OpenSearchOptions>(
        http,
        options,
        factory,
        participation,
        OpenSearchDialect.Instance,
        Infrastructure.Constants.HealthLog,
        logger);
