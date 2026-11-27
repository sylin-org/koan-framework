using Koan.AI.Cli;
using Koan.AI.Connector.OpenAI.Infrastructure;
using Koan.AI.Connector.OpenAI.Options;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Sources;
using Koan.AI.Providers;
using Koan.Core;
using Koan.Core.Logging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Koan.AI.Connector.OpenAI.Initialization;

internal sealed class OpenAiCliAdapterContributor : IAiProviderActivator
{
    public async ValueTask<AiProviderActivation?> Activate(
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        var sourceRegistry = services.GetRequiredService<IAiSourceRegistry>();
        var adapter = services.GetRequiredService<OpenAiCliAdapter>();
        var options = services.GetRequiredService<IOptionsMonitor<OpenAiOptions>>().CurrentValue;
        var logger = services.GetService<ILoggerFactory>()?.CreateLogger<OpenAiCliAdapterContributor>()
            ?? NullLogger<OpenAiCliAdapterContributor>.Instance;
        var catalog = services.GetService<IAiEndpointCatalog>();

        if (string.Equals(options.Transport, "cloud", StringComparison.OrdinalIgnoreCase))
        {
            RegisterDescriptor(
                catalog,
                options,
                AiEndpointState.Unavailable,
                version: null,
                detail: "Disabled because Koan:Ai:OpenAI:Transport is set to 'cloud'.");
            return null;
        }

        var forceCli = string.Equals(options.Transport, "cli", StringComparison.OrdinalIgnoreCase);
        var allowed = KoanEnv.Gate.Announce(new KoanMagic(
            Capability: "OpenAI Codex CLI transport",
            Risk: "Koan invokes the locally installed 'codex' CLI subprocess using local developer credentials.",
            Remedy: "set Koan:Ai:OpenAI:AllowCliInProduction=true or configure OPENAI_API_KEY for the Cloud API",
            Consent: options.AllowCliInProduction || forceCli), logger);

        if (!allowed)
        {
            RegisterDescriptor(
                catalog,
                options,
                AiEndpointState.Unavailable,
                version: null,
                detail: "CLI transport is disabled in Production unless AllowCliInProduction is true.");
            KoanLog.BootInfo(logger, Constants.LogActions.CliActivation, "inactive",
                ("reason", "production-gate"));
            return null;
        }

        var probe = services.GetService<CliReadinessProbe>()
            ?? new CliReadinessProbe(services.GetService<ICliProcessRunner>());
        var probeResult = await probe.ProbeAsync(
            options.CliExecutable,
            authIndicatorPaths: ["~/.codex/auth.json"],
            authEnvVars: [Constants.EnvironmentVariables.ApiKey],
            ct: cancellationToken).ConfigureAwait(false);

        var state = probeResult.State;
        if (state == CliReadinessState.Unauthenticated && !string.IsNullOrWhiteSpace(options.ApiKey))
        {
            state = CliReadinessState.Functional;
        }

        var endpointState = MapState(state);
        RegisterDescriptor(catalog, options, endpointState, probeResult.Version, probeResult.Detail);

        if (state != CliReadinessState.Functional)
        {
            KoanLog.BootInfo(logger, Constants.LogActions.CliActivation, "inactive",
                ("state", state.ToString()),
                ("reason", probeResult.Detail ?? "not-ready"));
            return null;
        }

        if (sourceRegistry.TryGetSource(Constants.Cli.Type, out _))
        {
            return new AiProviderActivation { Adapter = adapter };
        }

        var model = !string.IsNullOrWhiteSpace(options.CliModel)
            ? options.CliModel.Trim()
            : Constants.Cli.DefaultSentinelModel;
        var capabilities = BuildCapabilities(model);
        var source = BuildCliSource(capabilities, options.CliPriority);

        KoanLog.BootInfo(logger, Constants.LogActions.CliActivation, "ready",
            ("executable", options.CliExecutable),
            ("priority", options.CliPriority),
            ("version", probeResult.Version ?? "unknown"));

        return new AiProviderActivation
        {
            Adapter = adapter,
            Sources = [source]
        };
    }

    private static AiEndpointState MapState(CliReadinessState state) => state switch
    {
        CliReadinessState.Functional => AiEndpointState.Functional,
        CliReadinessState.Unauthenticated => AiEndpointState.Unauthenticated,
        _ => AiEndpointState.Unavailable
    };

    private static void RegisterDescriptor(
        IAiEndpointCatalog? catalog,
        OpenAiOptions options,
        AiEndpointState state,
        string? version,
        string? detail)
    {
        catalog?.Register(new AiEndpointDescriptor(
            Id: Constants.Cli.Type,
            Name: Constants.Cli.DisplayName,
            ProviderFamily: Constants.Adapter.Type,
            Transport: "cli",
            State: state,
            Version: version,
            Capabilities: OpenAiCliAdapter.SupportedCapabilities,
            BaselinePriority: options.CliPriority,
            SetupHint: Constants.Cli.SetupHint,
            Detail: detail));
    }

    private static IReadOnlyDictionary<string, AiCapabilityConfig> BuildCapabilities(string model) =>
        new Dictionary<string, AiCapabilityConfig>(StringComparer.OrdinalIgnoreCase)
        {
            [AiCapability.Chat] = new() { Model = model, AutoDownload = false },
            [AiCapability.Streaming] = new() { Model = model, AutoDownload = false },
            [AiCapability.Vision] = new() { Model = model, AutoDownload = false },
            [AiCapability.PdfIn] = new() { Model = model, AutoDownload = false },
            [AiCapability.JsonSchema] = new() { Model = model, AutoDownload = false },
            [AiCapability.Tools] = new() { Model = model, AutoDownload = false },
            [AiCapability.Imagine] = new() { Model = Constants.Cli.DefaultSentinelModel, AutoDownload = false }
        };

    private static AiSourceDefinition BuildCliSource(
        IReadOnlyDictionary<string, AiCapabilityConfig> capabilities,
        int priority) =>
        new()
        {
            Name = Constants.Cli.Type,
            Provider = Constants.Cli.Type,
            Priority = priority,
            Policy = Constants.Cli.Policy,
            Members =
            [
                new AiMemberDefinition
                {
                    Name = Constants.Cli.Member,
                    ConnectionString = Constants.Cli.Endpoint,
                    Order = 0,
                    Capabilities = capabilities,
                    Origin = Constants.Cli.Origin,
                    IsAutoDiscovered = false,
                    HealthState = MemberHealthState.Healthy
                }
            ],
            Capabilities = capabilities,
            Origin = Constants.Cli.Origin,
            IsAutoDiscovered = false
        };
}
