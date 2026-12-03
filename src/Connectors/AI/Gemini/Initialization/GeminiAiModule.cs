using Koan.AI.Cli;
using Koan.AI.Connector.Gemini.Infrastructure;
using Koan.AI.Connector.Gemini.Options;
using Koan.AI.Contracts;
using Koan.AI.Resilience;
using Koan.Core;
using Koan.Core.Modules;
using Koan.Core.Provenance;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Koan.AI.Connector.Gemini.Initialization;

public sealed class GeminiAiModule : KoanModule
{
    public override void Register(IServiceCollection services)
    {
        services.AddKoanOptions<GeminiOptions>(Constants.Section);
        services.AddAiProvider(sp =>
        {
            var options = sp.GetRequiredService<IOptionsMonitor<GeminiOptions>>().CurrentValue;
            return new GeminiAdapter(
                GeminiAdapter.CreateHttp(
                    options,
                    AiRetryOptions.Resolve(sp),
                    sp.GetRequiredService<TimeProvider>()),
                sp.GetRequiredService<ILogger<GeminiAdapter>>(),
                options);
        });
        services.AddAiProvider(sp =>
        {
            var options = sp.GetRequiredService<IOptionsMonitor<GeminiOptions>>().CurrentValue;
            return new GeminiCliAdapter(options, sp.GetService<ICliProcessRunner>());
        });
    }

    public override void Report(ProvenanceModuleWriter module, IConfiguration cfg, IHostEnvironment env) =>
        module.Describe(Version);
}
