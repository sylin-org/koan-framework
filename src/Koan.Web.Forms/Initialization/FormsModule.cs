using Koan.Core;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Modules;
using Koan.Core.Ordering;
using Koan.Core.Provenance;
using Koan.Web.Controllers;
using Koan.Web.Forms.Filters;
using Koan.Web.Forms.Hosting;
using Koan.Web.Forms.Serialization;
using Koan.Web.Forms.Services;
using Koan.Web.Hosting;
using Koan.Web.Initialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Koan.Web.Forms.Initialization;

[After(typeof(WebModule))]
[ProvidesCapability("koan.web.forms")]
public sealed class FormsModule : KoanModule
{
    public override void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<IFormWriteReader, SentFormWriteReader>();
        services.TryAddSingleton<IWriteAnswerStrategy, FormWriteAnswerStrategy>();
        services.TryAddSingleton<IFormRefusalEnricher, FormRefusalEnricher>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IKoanWebPipelineContributor, FormMethodPipelineContributor>());
        services.TryAddEnumerable(ServiceDescriptor.Transient<IConfigureOptions<MvcOptions>, FormsMvcOptionsSetup>());
    }

    public override void Report(ProvenanceModuleWriter module, IConfiguration cfg, IHostEnvironment env)
    {
        module.Describe(Version);
        module.AddNote("Opt-in HTML form binding, _method override, PRG 303 redirects, and form refusal enrichment enabled.");
    }

    private sealed class FormsMvcOptionsSetup : IConfigureOptions<MvcOptions>
    {
        public void Configure(MvcOptions options)
        {
            options.InputFormatters.Add(new EntityFormInputFormatter());
            options.Conventions.Add(new FormPatchConsumesConvention());
        }
    }
}
