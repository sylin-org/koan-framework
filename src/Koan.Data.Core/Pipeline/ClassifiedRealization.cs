using Koan.Core;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Core.Infrastructure;
using Koan.Data.Core.Model;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Koan.Data.Core.Pipeline;

/// <summary>
/// SEC-0045 §1: a declaration that demands encryption at rest needs a realization. An Entity member whose
/// <c>FieldPolicy.EncryptAtRest</c> is true (<c>[Classified]</c>, <c>[Pii]</c>, <c>[Phi]</c>, <c>[Pci]</c>,
/// <c>[Secret]</c>), at the top level or nested, with no field-transform contributor registered would be stored in the
/// clear. That is a convenience risky only in Production, so it follows the shared posture law (ARCH-0128): Production
/// refuses the host unless consent is given; a lower environment starts and says so once.
/// </summary>
internal static class ClassifiedRealization
{
    internal const string Package = "Sylin.Koan.Classification";

    /// <summary>Gates a host whose catalog declares an encrypt-at-rest member and which registers no realization.</summary>
    public static void Demand(EntityCatalog? catalog, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (catalog is null) return;

        var demands = catalog.Descriptors
            .SelectMany(static descriptor => descriptor.EncryptedAtRest()
                .Select(member => (Entity: descriptor.EntityType.FullName ?? descriptor.EntityType.Name, Member: member)))
            .Distinct()
            .OrderBy(static demand => demand.Entity, StringComparer.Ordinal)
            .ThenBy(static demand => demand.Member, StringComparer.Ordinal)
            .ToArray();
        if (demands.Length == 0 || Realized(services)) return;

        var members = string.Join("; ", demands.Select(static demand => $"Entity '{demand.Entity}' member '{demand.Member}'"));
        var magic = new KoanMagic(
            Capability: "storing classified members without encryption at rest",
            Risk: $"encryption at rest is declared but not realized ({members}): no field-transform contributor "
                + $"({nameof(IFieldTransformContributor)}) is registered, so each value is stored in the clear",
            Remedy: $"reference the {Package} package (project Koan.Classification), declare the member [Privileged] "
                + $"if it need not be encrypted, or set {ConfigurationConstants.AllowUnencryptedClassified}=true to "
                + "accept clear storage (SEC-0045)",
            Consent: services.GetService<IConfiguration>() is { } configuration
                && Koan.Core.Configuration.Read(configuration, ConfigurationConstants.AllowUnencryptedClassified, false));

        var logger = services.GetService<ILoggerFactory>()?.CreateLogger("Koan.Data.Classification");
        if (services.GetService<KoanEnvironment>() is { } environment)
            KoanEnv.Gate.Enforce(magic, environment.Snapshot, logger);
        else
            KoanEnv.Gate.Enforce(magic, logger: logger);
    }

    // Asked of the container, not of a resolved contributor: resolving one would build its key provider at this point.
    private static bool Realized(IServiceProvider services)
        => services.GetService<IServiceProviderIsService>() is { } registry
            ? registry.IsService(typeof(IFieldTransformContributor))
            : services.GetServices<IFieldTransformContributor>().Any();
}
