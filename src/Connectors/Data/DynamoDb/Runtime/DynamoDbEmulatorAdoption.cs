using System.Globalization;
using Koan.Aws.Shared;
using Koan.Core;
using Koan.Core.Logging;
using Koan.Data.Connector.DynamoDb.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Koan.Data.Connector.DynamoDb.Runtime;

/// <summary>
/// The one decision about adopting a locally running AWS Emulator (STOR-0013 files under
/// <c>~/.aws/emulator/&lt;port&gt;/</c>, read by the shared <see cref="AwsEmulatorDiscovery"/>). It runs only
/// when nothing says where DynamoDB is — no connection string, no endpoint, no keys, no region — and no
/// explicit <c>AWS_*</c> variable is set, because either of those is the operator already answering. Adoption is
/// a <see cref="KoanMagic"/> passed to <see cref="KoanEnv.Gate"/>: silent in Development, announced in
/// Staging/Test/CI, refused in Production without consent. The decision is lazy (the factory asks only for a
/// route that is still automatic) and taken once per host; it is reported redacted, never with a key.
/// </summary>
internal sealed class DynamoDbEmulatorAdoption
{
    private readonly Lazy<DynamoDbEmulatorDecision> _decision;

    public DynamoDbEmulatorAdoption(
        IOptions<DynamoDbOptions> options,
        ILogger<DynamoDbEmulatorAdoption> logger,
        IHostEnvironment? environment = null,
        KoanEnvironment? posture = null)
        : this(options.Value, logger, environment, Environment.GetEnvironmentVariable, posture?.Snapshot.AllowMagicInProduction)
    {
    }

    internal DynamoDbEmulatorAdoption(
        DynamoDbOptions options,
        ILogger? logger,
        IHostEnvironment? environment,
        Func<string, string?> readEnvironment,
        bool? allowMagicInProduction = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(readEnvironment);
        _decision = new Lazy<DynamoDbEmulatorDecision>(() =>
        {
            var decision = Decide(options, readEnvironment,
                magic => KoanEnv.Gate.Announce(magic, logger, environment, allowMagicInProduction));
            KoanLog.BootInfo(logger, Constants.LogActions.EmulatorDiscovery, decision.Outcome,
                ("emulator", decision.Describe()));
            return decision;
        }, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public DynamoDbEmulatorDecision Decision => _decision.Value;

    internal static KoanMagic Magic(bool consent) => new(
        Capability: "AWS Emulator adoption for DynamoDB",
        Risk: "Koan reads the emulator files under ~/.aws/emulator and points the data source at whatever emulator "
            + "is running, so in production the store your users write to would be an in-memory local emulator.",
        Remedy: "configure Koan:Data:Sources:<source>:ConnectionString or Koan:Data:DynamoDb:Endpoint explicitly, "
            + "or set Koan:Data:DynamoDb:AllowEmulatorDiscoveryInProduction to accept adoption there",
        Consent: consent);

    /// <summary>
    /// The pure decision. <paramref name="gate"/> receives the <see cref="KoanMagic"/> and answers whether the
    /// environment allows it; it runs only after configuration and explicit AWS variables have been ruled out.
    /// </summary>
    internal static DynamoDbEmulatorDecision Decide(
        DynamoDbOptions options,
        Func<string, string?> readEnvironment,
        Func<KoanMagic, bool> gate)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(readEnvironment);
        ArgumentNullException.ThrowIfNull(gate);

        if (!AwsRoute.IsAutomaticValue(options.ConnectionString) || HasTypedPlacement(options))
            return new DynamoDbEmulatorDecision(null, Constants.EmulatorOutcomes.Configured);
        if (!options.DiscoverEmulator)
            return new DynamoDbEmulatorDecision(null, Constants.EmulatorOutcomes.Disabled);

        var explicitVariable = AwsEmulatorDiscovery.ExplicitAwsEnvironmentVariable(readEnvironment);
        if (explicitVariable is not null)
            return new DynamoDbEmulatorDecision(null, Constants.EmulatorOutcomes.ExplicitAwsEnvironment, explicitVariable);

        if (!gate(Magic(options.AllowEmulatorDiscoveryInProduction)))
            return new DynamoDbEmulatorDecision(null, Constants.EmulatorOutcomes.RefusedInProduction);

        var root = string.IsNullOrWhiteSpace(options.EmulatorDirectory) ? null : options.EmulatorDirectory.Trim();
        var running = AwsEmulatorDiscovery.DiscoverAll(root);
        if (running.Count == 0)
            return new DynamoDbEmulatorDecision(null, Constants.EmulatorOutcomes.NotFound);

        // The lowest port is taken; the report says so when several emulators left their files.
        var endpoint = running[0];
        var detail = running.Count > 1
            ? string.Format(CultureInfo.InvariantCulture, Constants.EmulatorOutcomes.LowestOfFormat, running.Count)
            : null;

        // A config without its key pair (mid-write, or a crashed run) cannot sign a request: it is not adopted,
        // and the route falls back to the SDK chain instead of failing on half a credential pair.
        if (endpoint.AccessKey is null || endpoint.SecretKey is null)
            return new DynamoDbEmulatorDecision(null, Constants.EmulatorOutcomes.IncompleteCredentials,
                endpoint.Redacted);

        return new DynamoDbEmulatorDecision(endpoint, Constants.EmulatorOutcomes.Adopted, detail);
    }

    /// <summary>
    /// Boot-report form: the same decision from raw configuration, with the gate evaluated but not announced.
    /// Observation only — it reads local files and never contacts an endpoint.
    /// </summary>
    internal static DynamoDbEmulatorDecision Observe(
        IConfiguration configuration,
        IHostEnvironment? environment,
        Func<string, string?> readEnvironment)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return Decide(
            FromConfiguration(configuration),
            readEnvironment,
            magic => KoanEnv.Gate.Evaluate(magic, environment,
                Koan.Core.Configuration.Read(configuration, Koan.Core.Infrastructure.Constants.Configuration.Koan.AllowMagicInProduction, false)) != MagicVerdict.Refused);
    }

    internal static DynamoDbOptions FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var defaults = new DynamoDbOptions();
        var defaultOwner = configuration[Constants.Configuration.DefaultSourceAdapter];
        var ownsDefault = string.IsNullOrWhiteSpace(defaultOwner) ||
            string.Equals(defaultOwner.Trim(), Constants.Provider, StringComparison.OrdinalIgnoreCase);

        var connection = new[]
        {
            configuration[Constants.Configuration.ConnectionString],
            configuration.GetConnectionString(Constants.Configuration.StandardConnectionStringName),
            ownsDefault ? configuration[Constants.Configuration.DefaultSourceConnectionString] : null
        }.FirstOrDefault(static value => !AwsRoute.IsAutomaticValue(value));

        return new DynamoDbOptions
        {
            ConnectionString = connection?.Trim() ?? Constants.Auto,
            Endpoint = configuration[Constants.Configuration.Endpoint],
            AccessKey = configuration[Constants.Configuration.AccessKey],
            SecretKey = configuration[Constants.Configuration.SecretKey],
            Region = configuration[Constants.Configuration.Region],
            CaCertificatePath = configuration[Constants.Configuration.CaCertificatePath],
            DiscoverEmulator = Flag(configuration, Constants.Configuration.DiscoverEmulator, defaults.DiscoverEmulator),
            EmulatorDirectory = configuration[Constants.Configuration.EmulatorDirectory],
            AllowEmulatorDiscoveryInProduction = Flag(configuration,
                Constants.Configuration.AllowEmulatorDiscoveryInProduction, defaults.AllowEmulatorDiscoveryInProduction)
        };
    }

    /// <summary>
    /// The same "configured" the factory uses: any typed value <see cref="AwsRoute.Create"/> would keep
    /// (it drops blanks), so a route the factory resolves from typed options is never also reported adopted.
    /// It is checked field by field rather than by calling <c>Create</c>, because the decision and the boot report
    /// must not throw over a malformed value; the factory still rejects that value correctively.
    /// </summary>
    private static bool HasTypedPlacement(DynamoDbOptions options) =>
        !string.IsNullOrWhiteSpace(options.Endpoint) ||
        !string.IsNullOrWhiteSpace(options.AccessKey) ||
        !string.IsNullOrWhiteSpace(options.SecretKey) ||
        !string.IsNullOrWhiteSpace(options.Region) ||
        !string.IsNullOrWhiteSpace(options.CaCertificatePath);

    private static bool Flag(IConfiguration configuration, string key, bool fallback) =>
        bool.TryParse(configuration[key], out var value) ? value : fallback;
}
