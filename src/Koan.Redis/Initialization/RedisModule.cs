using Koan.Core;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Modules;
using Koan.Core.Orchestration.Abstractions;
using Koan.Core.Services;
using Koan.Redis.Connections;
using Koan.Redis.Discovery;
using Koan.Redis.Options;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Koan.Redis.Initialization;

[KoanService(ServiceKind.Other, "redis", "Redis",
    Subtype = "shared-backend",
    ContainerImage = "redis",
    DefaultTag = "8.8.0",
    DefaultPorts = [6379],
    Capabilities = ["protocol=redis"],
    Volumes = ["./Data/redis-8.8:/data"],
    AppEnv = ["ConnectionStrings__Redis={host}:{port}"],
    Scheme = "redis",
    Host = "redis",
    EndpointPort = 6379,
    UriPattern = "redis://{host}:{port}",
    LocalScheme = "redis",
    LocalHost = "localhost",
    LocalPort = 6379,
    LocalPattern = "redis://{host}:{port}")]
public sealed class RedisModule : KoanModule
{
    public override void Register(IServiceCollection services)
    {
        services.AddKoanOptions<RedisOptions>(Infrastructure.Constants.Configuration.Section);
        services.AddSingleton<IConfigureOptions<RedisOptions>, RedisOptionsConfigurator>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IServiceDiscoveryAdapter, RedisDiscoveryAdapter>());
        services.AddSingleton<RedisConnectionProvider>();
        services.AddSingleton<IRedisConnectionProvider>(static services =>
            services.GetRequiredService<RedisConnectionProvider>());
        services.AddSingleton<IConnectionMultiplexer>(static services =>
            services.GetRequiredService<RedisConnectionProvider>().GetDefault());
        services.AddSingleton<RedisAdapter>();
        services.AddSingleton(static services => services.GetRequiredService<RedisAdapter>()
            .Declare(services.GetRequiredService<IOptions<RedisOptions>>().Value.ConnectionString));
    }

    public override void Report(
        Koan.Core.Provenance.ProvenanceModuleWriter module,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        module.Describe(Version);
        var connection = Configuration.ReadFirstWithSource(
            configuration,
            "auto",
            Infrastructure.Constants.Configuration.StandardConnectionString,
            Infrastructure.Constants.Configuration.ConnectionString,
            Infrastructure.Constants.Discovery.RedisUrl,
            Infrastructure.Constants.Discovery.RedisConnectionString);
        module.PublishConfigValue(Infrastructure.RedisProvenanceItems.ConnectionString, connection);
        module.AddNote("One host-owned connection is shared per distinct Redis endpoint.");
    }
}
