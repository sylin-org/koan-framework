using Koan.Core;
using Koan.Core.Composition;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Modules;
using Koan.Core.Provenance;
using Koan.Data.Core.Pipeline;
using Koan.Web.Authorization;
using Koan.Web.Hosting;
using Koan.Web.Sse.Infrastructure;
using Koan.Web.Sse.Options;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Koan.Web.Sse.Initialization;

[ProvidesCapability("koan.web.sse")]
public sealed class SseModule : KoanModule
{
    public override void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddKoanOptions<KoanSseOptions>(Constants.Configuration.Section);
        services.TryAddSingleton(typeof(SseHub<>));
        services.TryAddSingleton<SseEntityChangeHub>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IEntityChangeSink, SseEntityChangeSink>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IKoanEndpointContributor, StreamChangesEndpointContributor>());
    }

    // ARCH-0155: each [StreamChanges] Entity's stream is an exposure, under the Entity's read gate.
    public override void ReportComposition(KoanCompositionBuilder composition, IServiceProvider services)
    {
        if (services.GetService<Microsoft.AspNetCore.Mvc.Infrastructure.IActionDescriptorCollectionProvider>() is { } actions
            && services.GetService<IAccessGateCache>() is { } gates)
        {
            var fallback = services.GetService<IOptions<AuthorizeOptions>>()?.Value.DefaultDecision ?? AuthorizeDefault.Allow;
            StreamChangesExposure.Report(composition, actions, gates, fallback);
        }
    }

    public override void Report(
        ProvenanceModuleWriter module,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(configuration);

        module.Describe(Version);
        var options = new KoanSseOptions();
        configuration.GetSection(Constants.Configuration.Section).Bind(options);
        var state = options.DefaultEvent == KoanSseOptions.DefaultEventName
            ? ProvenanceSettingState.Default
            : ProvenanceSettingState.Configured;

        module.AddSetting(
            "default-event",
            options.DefaultEvent,
            source: BootSettingSource.AppSettings,
            sourceKey: $"{Constants.Configuration.Section}:{Constants.Configuration.Keys.DefaultEvent}",
            state: state);

        module.AddSetting(
            "heartbeat",
            options.Heartbeat > TimeSpan.Zero ? options.Heartbeat.ToString() : "off",
            source: BootSettingSource.AppSettings,
            sourceKey: $"{Constants.Configuration.Section}:{Constants.Configuration.Keys.Heartbeat}",
            state: options.Heartbeat == KoanSseOptions.DefaultHeartbeat
                ? ProvenanceSettingState.Default
                : ProvenanceSettingState.Configured);

        module.AddNote(
            "Sse.Stream available; request cancellation, per-frame flush and heartbeat enabled; SseHub<T> fans out within this process; replay belongs to the application");
    }
}
