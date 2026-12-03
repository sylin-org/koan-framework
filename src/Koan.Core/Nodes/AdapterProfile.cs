using Koan.Core.Http;
using Koan.Core.Naming;
using Koan.Core.Security;

namespace Koan.Core.Nodes;

/// <summary>
/// What an adapter declares about itself as data (core layer 2): the bound on its probe, steps and first use, and the
/// credential it expects, the HTTP it speaks and the grammar of the names it is issued. Compose checks it before anything runs.
/// </summary>
public sealed record AdapterProfile
{
    /// <summary>How long first use waits for a run in flight, and the bound on each probe and step (default 30 s).
    /// Positive and finite.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Where the credential comes from; <see cref="CredentialResolver.NoneExpected"/> when there is none.</summary>
    public CredentialResolver Credential { get; init; } = CredentialResolver.NoneExpected;

    /// <summary>
    /// The HTTP the owner speaks to its route, or null when it speaks none. Declared, the node hands its owner one
    /// <see cref="AdapterHttp"/> bound to the resolved route and credential (<see cref="AdapterNode.Http"/>); the owner
    /// builds no client and holds no key.
    /// </summary>
    public HttpProfile? Http { get; init; }

    /// <summary>
    /// The grammar of the names the adapter's family issues it (a container, a bucket, a queue), or null when it is
    /// issued none. Compose checks a declared limit is positive.
    /// </summary>
    public NameGrammar? Names { get; init; }
}
