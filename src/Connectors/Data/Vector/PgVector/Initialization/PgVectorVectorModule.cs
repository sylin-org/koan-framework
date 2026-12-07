using System.Globalization;
using Koan.Core;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Modules;
using Koan.Core.Orchestration.Abstractions;
using Koan.Core.Provenance;
using Koan.Data.Relational.Npgsql;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Connector.PgVector.Discovery;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Koan.Data.Vector.Connector.PgVector.Initialization;

/// <summary>Registers pgvector by package reference.</summary>
public sealed class PgVectorVectorModule : KoanModule
{
    public override void Register(IServiceCollection services)
    {
        services.AddKoanOptions<PgVectorOptions>(PgVectorOptions.Section);
        services.AddSingleton<IConfigureOptions<PgVectorOptions>, PgVectorOptionsConfigurator>();
        services.TryAddSingleton<NpgsqlConnector>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IServiceDiscoveryAdapter, PgVectorDiscoveryAdapter>());
        services.AddSingleton<PgVectorVectorAdapterFactory>();
        services.AddSingleton<IVectorAdapterFactory>(static provider =>
            provider.GetRequiredService<PgVectorVectorAdapterFactory>());
    }

    public override void Report(
        ProvenanceModuleWriter module,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        module.Describe(Version);
        var defaults = new PgVectorOptions();
        var endpoint = Configuration.ReadFirstWithSource(
            configuration,
            defaults.ConnectionString,
            Infrastructure.Constants.Configuration.Keys.ConnectionString,
            "ConnectionStrings:PgVector",
            Infrastructure.Constants.Configuration.PairedConnectionString,
            "ConnectionStrings:Postgres");
        var timeout = Configuration.ReadWithSource(
            configuration,
            Infrastructure.Constants.Configuration.Keys.CommandTimeoutSeconds,
            defaults.CommandTimeoutSeconds);
        module.AddSetting("Store", NpgsqlConnector.DisplayRoute(endpoint.Value), source: endpoint.Source,
            consumers: [typeof(PgVectorVectorAdapterFactory).FullName!], sourceKey: endpoint.ResolvedKey);
        module.AddSetting("CommandTimeoutSeconds", timeout.Value.ToString(CultureInfo.InvariantCulture), source: timeout.Source,
            consumers: [typeof(PgVectorVectorAdapterFactory).FullName!], sourceKey: timeout.ResolvedKey);
        module.AddNote("PostgreSQL exact vector search; shape comes from VectorSpacePlan and metadata predicates execute in JSONB.");
    }
}
