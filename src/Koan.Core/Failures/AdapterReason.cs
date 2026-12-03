namespace Koan.Core.Failures;

/// <summary>
/// Why an adapter's route or node cannot serve right now (ARCH-0151, core layer 5.2 and the Probe mandate in 3). A
/// probe answers with the first four; a node's state carries any of them, with a message and a correction.
/// </summary>
/// <remarks>
/// A reason describes a place, not a call. A failed call is an <see cref="AdapterFailureKind"/>; where one stands for a
/// reason, <see cref="AdapterFailureKinds"/> converts it with <c>AdapterReason.From(kind)</c>, the one bridge between
/// the two words.
/// </remarks>
public enum AdapterReason
{
    /// <summary>Nothing answered at the route: refused, unresolved, timed out, or the server is unable to serve.</summary>
    Unreachable,

    /// <summary>A server answered and refused the credential, or none was presented. The server is there.</summary>
    Unauthenticated,

    /// <summary>What the route names is not present on this machine: an executable, a model file, a runtime.</summary>
    NotInstalled,

    /// <summary>The server answered, but something the adapter needs from it is absent (a database, an extension, a
    /// model), or a node this one depends on is not ready.</summary>
    MissingDependency,

    /// <summary>The configuration is present but cannot work as written.</summary>
    Misconfigured,

    /// <summary>Nothing is configured, and nothing was discovered.</summary>
    NotConfigured,

    /// <summary>The configuration turned this off.</summary>
    Disabled,

    /// <summary>The host is shutting down and the adapter is draining.</summary>
    Stopping
}
