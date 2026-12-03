using Koan.Cache.Abstractions;
using Koan.Cache.Abstractions.Stores;
using Koan.Cache.Adapter.Redis.Options;
using Koan.Cache.Adapter.Redis.Stores;
using Koan.Cache.Adapter.Redis.Infrastructure;
using Koan.Core;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Modules;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Koan.Cache.Adapter.Redis.Initialization;

/// <summary>
/// Reference = Intent: referencing <c>Koan.Cache.Adapter.Redis</c> registers the Redis store
/// (<see cref="RedisCacheStore"/>) as the Remote tier, and brings <c>Koan.Communication.Connector.Redis</c>, which
/// carries the cache's peer invalidations to every node over the same Redis.
/// </summary>
/// <remarks>
/// <c>Koan.Redis</c> owns the shared endpoint and host-lifetime connection; the connector owns the broadcast transport.
/// This module owns only Cache storage and placement; referencing it does not activate a Data provider.
/// </remarks>
public sealed class RedisCacheModule : KoanModule
{
    public override void Register(IServiceCollection services)
    {
        // Options
        services.AddKoanOptions<RedisCacheAdapterOptions>(Constants.Configuration.Section);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICacheStore, RedisCacheStore>());
    }

    public override void Report(Koan.Core.Provenance.ProvenanceModuleWriter module, IConfiguration cfg, IHostEnvironment env)
    {
        module.Describe(Version);

        module.AddSetting("CacheStore", $"{Constants.ProviderId} (Remote, [ProviderPriority({Constants.ProviderPriority})])");
        module.AddNote("Redis endpoint discovery and connection lifetime are owned by Sylin.Koan.Redis.");
        module.AddNote("Peer invalidations travel over Sylin.Koan.Communication.Connector.Redis.");
        module.AddNote("No Data provider is activated by this Cache adapter.");
    }
}
