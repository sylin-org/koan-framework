using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Koan.Core;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Providers;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core;
using Koan.Data.Core.Readiness;
using Koan.Data.Vector.Infrastructure;
using VectorItems = Koan.Data.Vector.Infrastructure.VectorProvenanceItems;
using ProvenanceModes = Koan.Core.Hosting.Bootstrap.ProvenancePublicationModeExtensions;

namespace Koan.Data.Vector.Initialization;

public sealed class VectorDataModule : KoanModule
{
    public override void Register(IServiceCollection services)
    {
        services.AddKoanDataVector();
    }

    public override System.Threading.Tasks.Task Start(IServiceProvider services, System.Threading.CancellationToken ct)
    {
        var providers = services.GetService<VectorProviderCatalog>();
        var sources = services.GetService<DataSourceRegistry>();
        var nodes = services.GetService<DataSourceNodes>();
        if (providers is null || sources is null || nodes is null || providers.Candidates.Count == 0)
            return System.Threading.Tasks.Task.CompletedTask;

        var defaultProvider = services.GetService<IOptions<VectorDefaultsOptions>>()?.Value.DefaultProvider;
        var providerPreference = services.GetService<ProviderElections>()?.Get("Vector");
        var sourceAdapter = sources.GetSource("Default")?.Adapter;
        var required = !string.IsNullOrWhiteSpace(defaultProvider)
            ? defaultProvider
            : !string.IsNullOrWhiteSpace(providerPreference)
                ? providerPreference
                : !string.IsNullOrWhiteSpace(sourceAdapter) && providers.Find(sourceAdapter) is not null
                    ? sourceAdapter
                    : null;

        var elected = required is not null
            ? providers.Find(required)
            : providers.SelectAutomatic();

        if (elected is IDataSourceNodeFactory nodeFactory)
        {
            var plan = sources.GetPlan("Default", elected.Provider);
            var descriptor = nodeFactory.DeclareSource(services, plan);
            nodes.DeclareFamilyDefault("Vector", "vector", plan, descriptor, elected.Aliases);
        }

        return System.Threading.Tasks.Task.CompletedTask;
    }

    public override void Report(global::Koan.Core.Provenance.ProvenanceModuleWriter module, IConfiguration cfg, IHostEnvironment env)
    {
        module.Describe(Version);
        var defaultOptions = new VectorDefaultsOptions();
        var defaultProvider = Configuration.ReadWithSource<string?>(
            cfg,
            VectorItems.DefaultProvider.Key,
            defaultOptions.DefaultProvider);

        var display = string.IsNullOrWhiteSpace(defaultProvider.Value)
            ? "(auto)"
            : defaultProvider.Value;

        module.AddSetting(
            VectorItems.DefaultProvider,
            ProvenanceModes.FromConfigurationValue(defaultProvider),
            display,
            sourceKey: defaultProvider.ResolvedKey,
            usedDefault: defaultProvider.UsedDefault);
    }
}
