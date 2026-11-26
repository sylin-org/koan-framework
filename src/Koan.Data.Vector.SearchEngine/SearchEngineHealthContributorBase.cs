using Koan.Core.Logging;
using Koan.Data.Vector.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Koan.Data.Vector.SearchEngine;

/// <summary>Shared participation-aware health contributor base for search-engine vector connectors.</summary>
public abstract class SearchEngineHealthContributorBase<TOptions>(
    IHttpClientFactory http,
    IOptions<TOptions> options,
    SearchEngineVectorAdapterFactoryBase<TOptions> factory,
    IVectorAdapterParticipation participation,
    ISearchEngineVectorDialect dialect,
    string healthLogAction,
    ILogger? logger = null)
    : VectorAdapterHealthContributorBase(dialect.ProviderName, participation)
    where TOptions : SearchEngineVectorOptions
{
    protected override async Task ProbeSource(string source, CancellationToken ct)
    {
        using var client = new SearchEngineClient(http, factory.ResolveRoute(source), options.Value, dialect);
        await client.Probe(ct).ConfigureAwait(false);
        KoanLog.HealthDebug(logger, healthLogAction, "healthy", ("source", source));
    }
}
