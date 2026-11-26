using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.SearchEngine;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Koan.Data.Vector.Connector.ElasticSearch;

public sealed class ElasticSearchHealthContributor(
    IHttpClientFactory http,
    IOptions<ElasticSearchOptions> options,
    ElasticSearchVectorAdapterFactory factory,
    IVectorAdapterParticipation participation,
    ILogger<ElasticSearchHealthContributor>? logger = null)
    : SearchEngineHealthContributorBase<ElasticSearchOptions>(
        http,
        options,
        factory,
        participation,
        ElasticSearchDialect.Instance,
        Infrastructure.Constants.HealthLog,
        logger);
