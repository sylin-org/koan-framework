namespace Koan.Core.Nodes;

/// <summary>
/// "May this host create things": one decision for tables, buckets, queues and indexes (core layer 7, generalized from
/// data's relational DDL gate). The law is <see cref="KoanEnv.Gate"/> (ARCH-0128): creation is a production risk, so
/// it runs everywhere but Production, and there only with the source's consent or
/// <c>Koan:AllowMagicInProduction</c>. A provision step asks it before it creates anything: only the step knows whether
/// anything is missing, and a store that already holds what it needs is served in Production without consent.
/// </summary>
public static class ProvisioningGate
{
    /// <summary>The environment half of a refusal, the same wherever an operator meets it.</summary>
    public const string Refusal =
        "Automatic provisioning is not allowed in Production. Provision out of band, give the source its consent "
        + "(for a relational source, AllowProductionDdl), or set Koan:AllowMagicInProduction=true to accept automatic "
        + "provisioning framework-wide.";

    /// <summary>Provisioning as a production risk.</summary>
    /// <param name="consent">The source's own consent.</param>
    public static KoanMagic Magic(bool consent) => new(
        Capability: "automatic provisioning",
        Risk: "Koan creates tables, buckets, queues and indexes against whatever the route resolves to, which in "
            + "production is live infrastructure.",
        Remedy: "provision out of band, or give the source its consent to automatic provisioning",
        Consent: consent);

    /// <summary>Whether this host may create things, given the source's <paramref name="consent"/>.</summary>
    public static bool Allows(bool consent) => KoanEnv.Gate.Allows(Magic(consent));
}
