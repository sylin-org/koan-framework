using Koan.Core;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Modules;
using Koan.Core.Nodes;
using Koan.Core.Provenance;
using Koan.Data.Abstractions.Sources;
using Koan.Web.Auth.Connector.Atproto.Controllers;
using Koan.Web.Auth.Connector.Atproto.Hosting;
using Koan.Web.Auth.Connector.Atproto.Infrastructure;
using Koan.Web.Auth.Connector.Atproto.Options;
using Koan.Web.Auth.Connector.Atproto.Protocol;
using Koan.Web.Auth.Connector.Atproto.Storage;
using Koan.Web.Auth.Extensions;
using Koan.Web.Auth.Hosting;
using Koan.Web.Auth.Infrastructure;
using Koan.Web.Auth.Options;
using Koan.Web.Auth.Providers;
using Koan.Web.Extensions;
using Koan.Web.Hosting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Koan.Web.Auth.Connector.Atproto.Initialization;

public sealed class AtprotoAuthModule : KoanModule
{
    public override void Register(IServiceCollection services)
    {
        services.AddKoanOptions<AtprotoOptions>(Constants.Section);
        services.AddSingleton<IAuthProtocol, AtprotoProtocol>();
        services.AddSingleton<IApplicationUrlRule, AtprotoApplicationUrlRule>();
        services.AddSingleton(new AuthProviderDefinition(
            Constants.Provider,
            new ProviderOptions { Type = Constants.Protocol, DisplayName = "AT Protocol", Scopes = [Constants.BaseScope], Priority = 200 },
            Dependencies: [NodeDependency.OnCapability<IDataDefaultSource>()]));
        services.AddSingleton<AtprotoHttp>();
        services.AddSingleton(sp => new AtprotoSessionStore(sp.GetRequiredService<IDataProtectionProvider>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<AtprotoSessionStore>>(), sp.GetRequiredService<TimeProvider>()));
        services.AddHostedService(sp => new AtprotoSessionSweep(sp.GetRequiredService<AtprotoSessionStore>(),
            sp.GetRequiredService<IAuthProviderCatalog>().Find(Constants.Provider)!.Node, sp.GetRequiredService<TimeProvider>(), sp,
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<AtprotoSessionSweep>>()));
        services.AddSingleton(sp => new AtprotoSessions(sp.GetRequiredService<AtprotoSessionStore>(), sp.GetRequiredService<AtprotoHttp>(),
            sp.GetRequiredService<IOptions<AtprotoOptions>>(), sp.GetRequiredService<IOptions<AuthOptions>>(),
            sp.GetRequiredService<IAuthProviderCatalog>(), sp.GetRequiredService<IHostEnvironment>(), sp.GetRequiredService<KoanWebBaseUrl>(),
            sp.GetService<IHttpContextAccessor>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IAtprotoRepository>(sp => new AtprotoRepository(sp.GetRequiredService<AtprotoSessions>()));
        services.AddSingleton(sp => new AtprotoServiceAuth(sp.GetRequiredService<AtprotoSessions>(), sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<AtprotoServiceAuth>>()));
        services.AddKoanControllersFrom<AtprotoMetadataController>();
        services.AddAuthentication().AddScheme<AtprotoAuthenticationOptions, AtprotoAuthenticationHandler>(Constants.Provider, options =>
            RemoteScheme.Configure(Constants.Provider, options));
        services.AddOptions<AtprotoAuthenticationOptions>(Constants.Provider)
            .Configure<IDataProtectionProvider>((options, protection) =>
                options.StateDataFormat = new PropertiesDataFormat(protection.CreateProtector(Constants.PropertiesPurpose)));
    }

    public override void Report(Koan.Core.Provenance.ProvenanceModuleWriter module, IConfiguration cfg, IHostEnvironment env)
    {
        module.Describe(Version);
        module.AddNote("Native AT Protocol public-client OAuth; verified DID identity, guarded discovery, sessions as protected rows in the application's store, shared by every process over it. Web Auth owns provider eligibility and browser cookie lifecycle.");
    }
}
