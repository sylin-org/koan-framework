using Koan.Core.Routes;
using Koan.Core.Security;

namespace Koan.Core.Nodes;

/// <summary>
/// What an owner says about one provider source, so that the graph can compose, run and report it (core layer 5.2).
/// Register one with <c>services.AddSingleton(sp =&gt; new NodeDeclaration(...))</c>, or hand it to
/// <see cref="AdapterGraph.Declare"/> from the owner.
/// </summary>
/// <param name="Id">The node's id, unique in the host (<c>ai:lmstudio</c>, <c>data:main</c>).</param>
/// <param name="Family">The family that owns it (<c>data</c>, <c>ai</c>, <c>storage</c>).</param>
public sealed record NodeDeclaration(string Id, string Family)
{
    /// <summary>Whether host readiness counts it: the pillar elected it. A node a required node depends on is
    /// required too.</summary>
    public bool Required { get; init; }

    /// <summary>The configured route: an address, a connection string or a path; <c>auto</c> to discover it at
    /// reach; null when none is configured. Ignored when there is no <see cref="Probe"/>.</summary>
    public string? Route { get; init; }

    /// <summary>The service name discovery knows the route by, when <see cref="Route"/> is <c>auto</c>.</summary>
    public string? DiscoveryService { get; init; }

    /// <summary>Where the credential comes from; <see cref="CredentialResolver.NoneExpected"/> when there is none.</summary>
    public CredentialResolver Credential { get; init; } = CredentialResolver.NoneExpected;

    /// <summary>The owner's probe; null when it has nothing to reach, and reach is skipped.</summary>
    public IAdapterProbe? Probe { get; init; }

    /// <summary>The owner's type, which a capability dependency matches against.</summary>
    public Type? Owner { get; init; }

    /// <summary>What it needs.</summary>
    public IReadOnlyList<NodeDependency> Dependencies { get; init; } = [];

    /// <summary>The steps the owner's layers contribute.</summary>
    public IReadOnlyList<IInitializationStep> Steps { get; init; } = [];

    /// <summary>How long first use waits for a run in flight, and the bound on each probe and step.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>The owner's consent to provisioning where the environment would refuse it (a source's
    /// <c>AllowProductionDdl</c>).</summary>
    public bool ProvisionConsent { get; init; }

    /// <summary>How many child nodes it keeps before the least recently used is evicted.</summary>
    public int ChildCapacity { get; init; } = 256;
}
