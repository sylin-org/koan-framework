using Koan.Core;
using Koan.Core.Logging;
using Koan.Storage.Connector.S3.Infrastructure;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Koan.Storage.Connector.S3.Discovery;

/// <summary>
/// Runs after configuration binding so an explicit <c>Koan:Storage:Providers:S3:Endpoint</c> is already
/// present when the emulator question is asked.
/// </summary>
internal sealed class S3EmulatorDiscoveryConfigurator : IPostConfigureOptions<S3StorageOptions>
{
    private readonly IServiceProvider services;
    private readonly ILogger<S3EmulatorDiscoveryConfigurator>? logger;
    private readonly string? emulatorRoot;
    private readonly Func<string, string?>? environmentVariables;

    public S3EmulatorDiscoveryConfigurator(
        IServiceProvider services,
        ILogger<S3EmulatorDiscoveryConfigurator>? logger = null)
        : this(services, logger, emulatorRoot: null, environmentVariables: null)
    {
    }

    /// <summary>Test seam: read the emulator's files and the process environment from somewhere else.</summary>
    internal S3EmulatorDiscoveryConfigurator(
        IServiceProvider services,
        ILogger<S3EmulatorDiscoveryConfigurator>? logger,
        string? emulatorRoot,
        Func<string, string?>? environmentVariables)
    {
        this.services = services;
        this.logger = logger;
        this.emulatorRoot = emulatorRoot;
        this.environmentVariables = environmentVariables;
    }

    internal static KoanMagic Magic { get; } = new(
        Capability: "AWS Emulator S3 endpoint auto-discovery",
        Risk: "Koan reads ~/.aws/emulator and adopts whatever emulator is running there, which in production "
            + "means objects are written to an in-memory process instead of durable storage.",
        Remedy: "set Koan:Storage:Providers:S3:Endpoint explicitly, or set "
            + "Koan:Storage:Providers:S3:DiscoverEmulator=false");

    public void PostConfigure(string? name, S3StorageOptions options)
    {
        var allowed = services.GetService(typeof(KoanEnvironment)) is KoanEnvironment posture
            ? KoanEnv.Gate.Allows(Magic, posture.Snapshot)
            : KoanEnv.Gate.Allows(Magic, services.GetService(typeof(IHostEnvironment)) as IHostEnvironment);
        var adopted = S3EmulatorAdoption.TryAdopt(options, allowed, emulatorRoot, environmentVariables);
        if (adopted is null) return;

        // The provenance string is already redacted; KoanLog still de-identifies credential-shaped context once.
        KoanLog.BootInfo(logger, S3StorageConstants.Logging.Discovery, AdoptedOutcome, (EmulatorContextKey, adopted));
    }

    private const string AdoptedOutcome = "adopted";
    private const string EmulatorContextKey = "emulator";
}
