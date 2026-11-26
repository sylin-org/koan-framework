using Koan.Core;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Provenance;
using Koan.Data.Analytics.Web.Controllers;
using Koan.Web.Extensions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Koan.Data.Analytics.Web.Initialization;

public sealed class AnalyticsWebModule : KoanModule
{
    public override void Register(IServiceCollection services)
    {
        services.AddKoanControllersFrom<AnalyticsCatalogController>();
    }

    public override void Report(ProvenanceModuleWriter module, IConfiguration cfg, IHostEnvironment env)
    {
        module.Describe(Version);
        module.AddSetting(
            "routes.catalog",
            "/analytics/catalog",
            source: BootSettingSource.Auto,
            consumers: new[] { "Koan.Data.Analytics.Web" });
    }
}
