using Koan.Cache.Abstractions;
using Koan.Cache.Diagnostics;
using Koan.Cache.Pillars;
using Koan.Core;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Modules;
using Koan.Core.Semantics;
using Koan.Core.Composition;
using Koan.Core.Provenance;
using Koan.Cache.Composition;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Koan.Cache.Initialization;

/// <summary>Reference = Intent registration for the Cache pillar.</summary>
[ProvidesCapability("koan.cache")]
public sealed class CacheModule : KoanModule
{
    public override void Register(IServiceCollection services)
    {
        CachingPillarManifest.EnsureRegistered();
        CacheServices.Register(services);
    }

    public override void Report(ProvenanceModuleWriter module, IConfiguration cfg, IHostEnvironment env)
    {
        module.Describe(Version);

        // The defaults are the options' own (RC3): stated once, read here.
        var defaults = new Options.CacheOptions();
        var memoryDefaults = new Adapters.Memory.MemoryCacheAdapterOptions();
        var defaultRegion = Configuration.ReadWithSource(
            cfg,
            CacheConstants.Configuration.DefaultRegionKey,
            CacheConstants.Configuration.DefaultRegion);
        var singleflightTimeout = Configuration.ReadWithSource(
            cfg,
            CacheConstants.Configuration.DefaultSingleflightTimeout,
            defaults.DefaultSingleflightTimeout);
        var defaultTier = Configuration.ReadWithSource(
            cfg,
            CacheConstants.Configuration.DefaultTier,
            defaults.DefaultTier);
        var defaultTtl = Configuration.ReadWithSource(
            cfg,
            CacheConstants.Configuration.DefaultTtlSeconds,
            defaults.DefaultTtlSeconds);
        var defaultL1Ttl = Configuration.ReadWithSource<int?>(
            cfg,
            CacheConstants.Configuration.DefaultL1TtlSeconds,
            defaults.DefaultL1TtlSeconds);
        var broadcastInvalidation = Configuration.ReadWithSource(
            cfg,
            CacheConstants.Configuration.BroadcastInvalidationByDefault,
            defaults.BroadcastInvalidationByDefault);
        var memoryTagIndexCapacity = Configuration.Read(
            cfg,
            CacheConstants.Configuration.Memory.TagIndexCapacity,
            memoryDefaults.TagIndexCapacity);

        module.AddSetting(
            "DefaultRegion",
            defaultRegion.Value ?? CacheConstants.Configuration.DefaultRegion,
            source: defaultRegion.Source,
            consumers: ["Koan.Cache.RegionResolver"]);
        module.AddSetting(
            "DefaultSingleflightTimeout",
            singleflightTimeout.Value.ToString(),
            source: singleflightTimeout.Source,
            consumers: ["Koan.Cache.Singleflight"]);
        module.AddSetting("DefaultTier", defaultTier.Value.ToString(), source: defaultTier.Source, consumers: ["Koan.Cache.Client"]);
        module.AddSetting("DefaultTtlSeconds", defaultTtl.Value.ToString(), source: defaultTtl.Source, consumers: ["Koan.Cache.Client"]);
        module.AddSetting("DefaultL1TtlSeconds", defaultL1Ttl.Value?.ToString() ?? "derived", source: defaultL1Ttl.Source, consumers: ["Koan.Cache.Layered"]);
        module.AddSetting("BroadcastInvalidationByDefault", broadcastInvalidation.Value.ToString(), source: broadcastInvalidation.Source, consumers: ["Koan.Cache.Coherence"]);
        module.AddSetting("BuiltInProvider", "memory ([ProviderPriority] floor)");
        module.AddSetting("MemoryTagIndexCapacity", memoryTagIndexCapacity.ToString());

        var traceKey = CacheTraceFilter.Read(cfg);
        var trace = new CacheTraceFilter(traceKey.Value);
        if (trace.IsEnabled)
            module.AddSetting("TraceKey", trace.TraceKey!, source: traceKey.Source, consumers: ["Koan.Cache.Diagnostics"], sourceKey: traceKey.ResolvedKey);

        module.AddNote("Runtime topology, policy, and coherence elections are reported through Koan composition facts.");
    }

    public override void ReportComposition(KoanCompositionBuilder composition, IServiceProvider services)
        => CacheCompositionFacts.Project(composition, services, GetType().FullName ?? Id);
}
