using Koan.Core;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Modules;
using Koan.Core.Provenance;
using Koan.Data.Vector.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Koan.Data.Vector.Connector.RedisVector.Initialization;

/// <summary>Registers Redis Search vector behavior while Koan.Redis retains connection lifecycle ownership.</summary>
public sealed class RedisVectorModule : KoanModule
{
    public override void Register(IServiceCollection services)
    {
        services.AddKoanOptions<RedisVectorOptions>(RedisVectorOptions.Section);
        services.AddSingleton<RedisVectorVectorAdapterFactory>();
        services.AddSingleton<IVectorAdapterFactory>(static provider =>
            provider.GetRequiredService<RedisVectorVectorAdapterFactory>());
    }

    public override void Report(
        ProvenanceModuleWriter module,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        module.Describe(Version);
        var endpoint = configuration.GetConnectionString("Redis") ?? "shared Koan.Redis route";
        module.AddSetting("Store", Redactor.DeIdentify(endpoint));
        module.AddNote("Exact Redis Search FLAT vectors; Koan.Redis remains the sole discovery, multiplexer, and disposal owner.");
    }
}
