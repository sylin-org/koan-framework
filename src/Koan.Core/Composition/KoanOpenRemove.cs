using Koan.Core.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Koan.Core.Composition;

/// <summary>
/// ARCH-0155 — an Entity whose removal any caller may reach is announced once at start, in every posture, naming each; in Production it
/// is a <see cref="KoanMagic"/> the application consents to (<see cref="Constants.Configuration.Koan.AllowOpenRemove"/>). SEC-0020's
/// default is unchanged: what changes is that the consequence is visible and, in Production, chosen.
/// </summary>
internal static class KoanOpenRemove
{
    /// <summary>The exposures of <paramref name="exposure"/> that are an open removal.</summary>
    public static IReadOnlyList<KoanExposure> Of(IEnumerable<KoanExposure> exposure) => exposure.Where(e => e.IsOpenRemove).ToArray();

    public static KoanMagic Magic(IReadOnlyList<KoanExposure> open, bool consent) => new(
        Capability: "anonymous removal on " + string.Join(", ", open.Select(e => e.Entity).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)),
        Risk: "any caller, anonymous included, can delete these Entities' rows",
        Remedy: $"declare [Access(Remove = ...)] on the Entity, or set {Constants.Configuration.Koan.AllowOpenRemove}=true",
        Consent: consent);

    /// <summary>Announces each open removal in <paramref name="exposure"/> and, in Production without consent, refuses.</summary>
    /// <returns>The open removals found.</returns>
    /// <exception cref="InvalidOperationException">Production, and the application gave no consent.</exception>
    public static IReadOnlyList<KoanExposure> Apply(
        IReadOnlyList<KoanExposure> exposure,
        in KoanEnvironmentSnapshot posture,
        bool consent,
        ILogger? logger)
    {
        var open = Of(exposure);
        if (open.Count == 0) return open;

        var magic = Magic(open, consent);
        if (KoanEnv.Gate.Evaluate(magic, posture) == MagicVerdict.Allowed)
        {
            // The gate is silent in Development; this announcement is not.
            logger?.LogInformation("Open remove: {Exposure}", string.Join("; ", open.Select(e => e.Line)));
            return open;
        }

        KoanEnv.Gate.Enforce(magic, posture, logger);
        return open;
    }

    /// <summary>
    /// The exposure was not collected, so whether any removal is open is unknown. Unknown is treated as open: in Production this
    /// refuses unless the application consented, and everywhere else it warns once.
    /// </summary>
    /// <exception cref="InvalidOperationException">Production, and the application gave no consent.</exception>
    public static void ApplyUncollected(in KoanEnvironmentSnapshot posture, bool consent, ILogger? logger)
    {
        var magic = new KoanMagic(
            Capability: "anonymous removal on Entities whose exposure could not be collected",
            Risk: "the host's exposure was not resolved at start, so any Entity's removal may be open to any caller, anonymous included",
            Remedy: $"correct the composition collection failure reported in the startup facts, or set {Constants.Configuration.Koan.AllowOpenRemove}=true",
            Consent: consent);

        if (KoanEnv.Gate.Evaluate(magic, posture) == MagicVerdict.Allowed)
        {
            // The gate is silent in Development; this warning is not.
            logger?.LogWarning("Open remove: exposure was not collected, so open removals are unknown. {Risk}", magic.Risk);
            return;
        }

        KoanEnv.Gate.Enforce(magic, posture, logger);
    }
}

/// <summary>ARCH-0155 — applies <see cref="KoanOpenRemove"/> at start, once the composition has resolved what the host exposes.</summary>
internal sealed class KoanExposureStartCheck(IServiceProvider services, KoanExposureRecord record, ILogger<KoanExposureStartCheck>? logger = null) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var consent = global::Koan.Core.Configuration.Read(
            services.GetService<IConfiguration>(), Constants.Configuration.Koan.AllowOpenRemove, false);
        if (record.Failed)
            KoanOpenRemove.ApplyUncollected(KoanEnv.GetSnapshot(services), consent, logger);
        else
            KoanOpenRemove.Apply(record.Entries, KoanEnv.GetSnapshot(services), consent, logger);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
