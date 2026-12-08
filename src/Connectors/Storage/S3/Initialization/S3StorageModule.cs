using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Koan.Core;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Modules;
using Koan.Storage.Abstractions;
using Koan.Storage.Connector.S3.Discovery;
using Koan.Storage.Connector.S3.Infrastructure;

namespace Koan.Storage.Connector.S3.Initialization;

public sealed class S3StorageModule : KoanModule
{
    public override void Register(IServiceCollection services)
    {
        // Bind S3 provider options
        services.AddKoanOptions<S3StorageOptions>(S3StorageConstants.Configuration.Section);

        // STOR-0013: adopt a running local AWS Emulator only after binding, so explicit configuration wins.
        services.AddSingleton<IPostConfigureOptions<S3StorageOptions>, S3EmulatorDiscoveryConfigurator>();

        // Register the storage provider
        services.AddSingleton<IBlobStore, S3StorageProvider>();
    }

    public override void Report(Koan.Core.Provenance.ProvenanceModuleWriter module, IConfiguration cfg, IHostEnvironment env)
    {
        module.Describe(Version);

        var endpoint = Read(cfg, S3StorageConstants.Configuration.Keys.Endpoint);
        var bucketPrefix = Read(cfg, S3StorageConstants.Configuration.Keys.BucketPrefix);
        var mossEndpoint = Read(cfg, S3StorageConstants.Configuration.Keys.MossEndpoint);

        var emulator = ReportedEmulator(
            cfg,
            KoanEnv.Gate.Allows(S3EmulatorDiscoveryConfigurator.Magic, env,
                Koan.Core.Configuration.Read(cfg, Koan.Core.Infrastructure.Constants.Configuration.Koan.AllowMagicInProduction, false)),
            emulatorRoot: null,
            environment: null);

        module.AddSetting(
            S3StorageConstants.Configuration.Keys.Endpoint,
            !string.IsNullOrWhiteSpace(endpoint) ? endpoint : emulator is not null ? "(aws-emulator auto)" : "(not set)");
        module.AddSetting(S3StorageConstants.Configuration.Keys.BucketPrefix, string.IsNullOrWhiteSpace(bucketPrefix) ? "(from AppIdentity)" : bucketPrefix);
        module.AddSetting(S3StorageConstants.Provenance.Emulator, emulator ?? "(none adopted)");
        module.AddSetting(
            S3StorageConstants.Provenance.Presign,
            string.IsNullOrWhiteSpace(mossEndpoint) ? "local SigV4" : $"moss {mossEndpoint}");
    }

    /// <summary>
    /// The emulator decision the facts report, asked through <see cref="S3EmulatorAdoption"/> on a throwaway
    /// options instance carrying every input that decision reads from configuration, so the facts cannot
    /// disagree with the endpoint actually adopted. The probe only carries the keys and trust root to the
    /// decision; nothing of them is written to provenance.
    /// </summary>
    internal static string? ReportedEmulator(
        IConfiguration cfg,
        bool gateAllows,
        string? emulatorRoot,
        Func<string, string?>? environment)
    {
        var probe = new S3StorageOptions
        {
            Endpoint = OrNull(Read(cfg, S3StorageConstants.Configuration.Keys.Endpoint)),
            AccessKey = OrNull(Read(cfg, S3StorageConstants.Configuration.Keys.AccessKey)),
            SecretKey = OrNull(Read(cfg, S3StorageConstants.Configuration.Keys.SecretKey)),
            CaCertificatePath = OrNull(Read(cfg, S3StorageConstants.Configuration.Keys.CaCertificatePath)),
            DiscoverEmulator = Core.Configuration.Read(
                cfg,
                $"{S3StorageConstants.Configuration.Section}:{S3StorageConstants.Configuration.Keys.DiscoverEmulator}",
                true)
        };

        return S3EmulatorAdoption.TryAdopt(probe, gateAllows, emulatorRoot, environment);
    }

    private static string? OrNull(string value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static string Read(IConfiguration cfg, string key)
        => Core.Configuration.Read(cfg, $"{S3StorageConstants.Configuration.Section}:{key}", "") ?? "";
}
