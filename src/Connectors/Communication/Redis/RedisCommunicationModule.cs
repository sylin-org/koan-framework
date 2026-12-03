using Koan.Communication.Adapters;
using Koan.Core;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Provenance;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Koan.Communication.Connector.Redis;

/// <summary>Reference = intent registration for the Redis FrameworkBroadcasts provider.</summary>
public sealed class RedisCommunicationModule : KoanModule
{
    public override void Register(IServiceCollection services)
    {
        services.AddKoanCommunication();
        services.AddOptions<RedisCommunicationOptions>()
            .BindConfiguration(RedisCommunicationAdapter.Section)
            .Validate(static value => value.BacklogBytes > 0, "Redis Communication BacklogBytes must be greater than zero.")
            .ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICommunicationAdapter, RedisCommunicationAdapter>());
    }

    public override void Report(ProvenanceModuleWriter module, IConfiguration cfg, IHostEnvironment env)
    {
        module.Describe(Version);
        module.AddSetting("Provider", RedisCommunicationAdapter.ProviderId);
        module.AddSetting("Candidate lanes", "FrameworkBroadcasts, while the shared Redis backend has a route");
        module.AddSetting("Assurance", "best effort: a node that is not subscribed misses the broadcast");
        module.AddNote("Without a Redis route it offers nothing and the built-in floor carries broadcasts.");
    }
}
