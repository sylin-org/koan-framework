using Koan.Core.Nodes;
using Koan.AI.Cli;
using Koan.AI.Connector.Anthropic.Infrastructure;
using Koan.AI.Connector.Anthropic.Options;
using Koan.AI.Contracts;
using Koan.AI.Resilience;
using Koan.Core;
using Koan.Core.Modules;
using Koan.Core.Provenance;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Koan.AI.Connector.Anthropic.Initialization;

[ProvidesCapability("koan.ai.provider.anthropic")]
public sealed class AnthropicAiModule : KoanModule
{
    public override void Register(IServiceCollection services)
    {
        services.AddKoanOptions<AnthropicOptions>(Constants.Section);
        services.AddKoanOptions<AnthropicCliOptions>(Constants.Cli.Section);
        services.AddAiProvider(sp =>
        {
            var options = EffectiveOptions(sp);
            return new AnthropicAdapter(sp.GetRequiredService<AdapterGraph>(), options, AiRetryOptions.Resolve(sp));
        });
        // The CLI runs on the vendor's key when one is configured.
        services.AddAiProvider(sp => new AnthropicCliAdapter(
            sp.GetRequiredService<IOptionsMonitor<AnthropicCliOptions>>().CurrentValue,
            sp.GetRequiredService<IOptionsMonitor<AnthropicOptions>>().CurrentValue.ApiKey,
            sp.GetService<ICliProcessRunner>(),
            AiCliOptions.Resolve(sp)));
    }

    /// <summary>The bound options, calling the <c>ConnectionStrings:Anthropic</c> endpoint when one is configured.</summary>
    private static AnthropicOptions EffectiveOptions(IServiceProvider sp)
    {
        var options = sp.GetRequiredService<IOptionsMonitor<AnthropicOptions>>().CurrentValue;
        var connection = sp.GetService<IConfiguration>()?.GetConnectionString(Constants.Configuration.ConnectionStringName);
        return string.IsNullOrWhiteSpace(connection) ? options : options.WithBaseUrl(connection.Trim());
    }

    public override void Report(
        ProvenanceModuleWriter module,
        IConfiguration cfg,
        IHostEnvironment env) =>
        module.Describe(Version);
}
