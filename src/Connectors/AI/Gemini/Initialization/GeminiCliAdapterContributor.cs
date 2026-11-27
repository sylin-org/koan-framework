using Koan.AI.Cli;
using Koan.AI.Connector.Gemini.Infrastructure;
using Koan.AI.Connector.Gemini.Options;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Sources;
using Koan.AI.Providers;
using Koan.Core;
using Koan.Core.Logging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Koan.AI.Connector.Gemini.Initialization;

internal sealed class GeminiCliAdapterContributor : IAiProviderActivator
{
    public async ValueTask<AiProviderActivation?> Activate(
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        var sourceRegistry = services.GetRequiredService<IAiSourceRegistry>();
        var adapter = services.GetRequiredService<GeminiCliAdapter>();
        var options = services.GetRequiredService<IOptionsMonitor<GeminiOptions>>().CurrentValue;
        var logger = services.GetService<ILogger<GeminiCliAdapterContributor>>()
                     ?? NullLogger<GeminiCliAdapterContributor>.Instance;
        var catalog = services.GetService<IAiEndpointCatalog>();

        if (string.Equals(options.Transport, "cloud", StringComparison.OrdinalIgnoreCase))
        {
            RegisterDescriptor(
                catalog,
                options,
                AiEndpointState.Unavailable,
                version: null,
                detail: "Disabled because Koan:Ai:Gemini:Transport is set to 'cloud'.");
            return null;
        }

        var forceCli = string.Equals(options.Transport, "cli", StringComparison.OrdinalIgnoreCase);
        var allowed = KoanEnv.Gate.Announce(new KoanMagic(
            Capability: "Google Gemini CLI transport",
            Risk: "Koan invokes the locally installed 'gemini' CLI subprocess using local developer credentials.",
            Remedy: "set Koan:Ai:Gemini:AllowCliInProduction=true or configure GEMINI_API_KEY for the Cloud API",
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
            authIndicatorPaths: ["~/.gemini/oauth_creds.json", "~/.gemini/google_accounts.json"],
            authEnvVars: [Constants.EnvVars.GeminiApiKey, Constants.EnvVars.GoogleApiKey],
            ct: cancellationToken).ConfigureAwait(false);

        if (probeResult.State == CliReadinessState.NotInstalled &&
            string.Equals(options.CliExecutable.Trim(), Constants.Defaults.CliExecutable, StringComparison.OrdinalIgnoreCase))
        {
            var agyProbe = await probe.ProbeAsync(
                "agy",
                authIndicatorPaths: ["~/.gemini/antigravity", "~/.gemini/antigravity-cli"],
                authEnvVars: [Constants.EnvVars.GeminiApiKey, Constants.EnvVars.GoogleApiKey],
                ct: cancellationToken).ConfigureAwait(false);

            if (agyProbe.State != CliReadinessState.NotInstalled)
            {
                probeResult = agyProbe;
            }
        }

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
        GeminiOptions options,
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
            Capabilities: GeminiCliAdapter.SupportedCapabilities,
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
