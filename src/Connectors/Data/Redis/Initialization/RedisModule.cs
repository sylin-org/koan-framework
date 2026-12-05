using Koan.Core;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Modules;
using Koan.Core.Provenance;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Stores;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Koan.Data.Connector.Redis.Initialization;

public sealed class RedisModule : KoanModule
{
    public override void Register(IServiceCollection services)
    {
        services.AddKoanOptions<RedisOptions>();
        services.AddSingleton<RedisAdapterFactory>();
        services.AddSingleton<IDataStoreFactory>(static provider => provider.GetRequiredService<RedisAdapterFactory>());
        services.AddSingleton<IDataSourceIntegrationFactory>(static provider => provider.GetRequiredService<RedisAdapterFactory>());
    }

    public override void Report(ProvenanceModuleWriter module, IConfiguration configuration, IHostEnvironment environment)
    {
        module.Describe(Version);
        module.AddNote("Redis uses direct keyed commands, native TTL, optimistic revision CAS, and bounded Koan-owned managed-set registries.");
        module.AddNote("External Redis sources are keyed-only unless the application registers a read-only Function.");
    }
}
