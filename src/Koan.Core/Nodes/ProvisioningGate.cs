using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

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

    /// <summary>
    /// Whether the host <paramref name="graph"/> belongs to may create things, given the source's
    /// <paramref name="consent"/>. The decision reads that host's environment and its own
    /// <c>Koan:AllowMagicInProduction</c>, never the process's: two hosts in one process decide for themselves. A graph
    /// composed without a host is judged as Production.
    /// </summary>
    public static bool Allows(AdapterGraph graph, bool consent)
    {
        ArgumentNullException.ThrowIfNull(graph);
        return KoanEnv.Gate.Allows(Magic(consent), graph.Environment ?? Unhosted.Instance, graph.AllowsMagicInProduction);
    }

    // The environment of a graph with no host: Production, so creation needs consent.
    private sealed class Unhosted : IHostEnvironment
    {
        public static readonly Unhosted Instance = new();
        public string EnvironmentName { get; set; } = Environments.Production;
        public string ApplicationName { get; set; } = string.Empty;
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
