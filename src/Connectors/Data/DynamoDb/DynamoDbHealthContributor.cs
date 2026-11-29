using Amazon.DynamoDBv2.Model;
using Koan.Core.Observability.Health;
using Koan.Data.Connector.DynamoDb.Runtime;
using Koan.Data.Core;
using Koan.Data.Core.Diagnostics;
using Koan.Data.Core.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.DynamoDb;

/// <summary>
/// Readiness per active source: one signed <c>ListTables</c> call (limit 1), which proves the endpoint, the TLS
/// trust, and the SigV4 identity together without touching any table or creating anything.
/// </summary>
internal sealed class DynamoDbHealthContributor : DataAdapterHealthContributorBase
{
    private readonly IServiceProvider _services;
    private readonly DynamoDbAdapterFactory _factory;

    public DynamoDbHealthContributor(
        IServiceProvider services,
        IDataDiagnostics diagnostics,
        DataProviderCatalog providers,
        DataDefaultProviderPlan defaultProvider)
        : base(Infrastructure.Constants.Provider, services, diagnostics, defaultProvider)
    {
        _services = services;
        _factory = providers.Find(Infrastructure.Constants.Provider) as DynamoDbAdapterFactory
            ?? throw new InvalidOperationException("The DynamoDB adapter is absent from the data catalog.");
    }

    protected override async Task ProbeSource(string source, CancellationToken ct)
    {
        var route = _factory.ResolveRoute(_services, source);
        var client = _services.GetRequiredService<DynamoDbClientManager>().Get(route);
        _ = await client.ListTablesAsync(new ListTablesRequest { Limit = 1 }, ct).ConfigureAwait(false);
    }
}
