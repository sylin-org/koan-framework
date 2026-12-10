using Koan.Core;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Modules;
using Koan.Core.Orchestration.Abstractions;
using Koan.Core.Provenance;
using Koan.Core.Services;
using Koan.Mongo.Connections;
using Koan.Mongo.Discovery;
using Koan.Mongo.Options;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Koan.Mongo.Initialization;

[KoanService(ServiceKind.Other, "mongo", "MongoDB",
    Subtype = "shared-backend",
    ContainerImage = "mongo",
    DefaultTag = "8.3.18",
    DefaultPorts = [27017],
    Capabilities = ["protocol=mongodb"],
    Volumes = ["./Data/mongo-8.3:/data/db"],
    AppEnv = ["ConnectionStrings__Mongo={scheme}://{host}:{port}"],
    Scheme = "mongodb",
    Host = "mongo",
    EndpointPort = 27017,
    UriPattern = "mongodb://{host}:{port}",
    LocalScheme = "mongodb",
    LocalHost = "localhost",
    LocalPort = 27017,
    LocalPattern = "mongodb://{host}:{port}")]
public sealed class MongoModule : KoanModule
{
    public override void Register(IServiceCollection services)
    {
        services.AddKoanOptions<MongoBackendOptions>(Infrastructure.Constants.Configuration.Section);
        services.AddSingleton<IConfigureOptions<MongoBackendOptions>, MongoBackendOptionsConfigurator>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IServiceDiscoveryAdapter, MongoBackendDiscoveryAdapter>());
        services.AddSingleton<MongoClientProvider>();
        services.AddSingleton<IMongoClientProvider>(static sp => sp.GetRequiredService<MongoClientProvider>());
        services.AddSingleton<MongoAdapter>();
        services.AddSingleton(static sp => sp.GetRequiredService<MongoAdapter>()
            .Declare(sp.GetRequiredService<IOptions<MongoBackendOptions>>().Value.ConnectionString));
    }

    public override void Report(
        ProvenanceModuleWriter module,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        module.Describe(Version);
        var connection = Configuration.ReadFirstWithSource(
            configuration,
            "auto",
            Infrastructure.Constants.Configuration.StandardConnectionString,
            Infrastructure.Constants.Configuration.ConnectionString,
            Infrastructure.Constants.Configuration.DefaultSourceConnectionString,
            Infrastructure.Constants.Configuration.DataConnectionString);
        module.PublishConfigValue(Infrastructure.MongoProvenanceItems.ConnectionString, connection);
        module.AddNote("One host-owned MongoClient is shared per distinct MongoDB route.");
    }
}
