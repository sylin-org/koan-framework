using Koan.Core.Hosting.App;

namespace Koan.Tests.MultiNodeContention.Support;

/// <summary>
/// The name of the replica a service provider belongs to, registered as a singleton on each replica. Code that runs
/// inside a request asks <see cref="Serving"/> which replica's provider <see cref="AppHost.Current"/> resolves to, so a
/// spec can prove that Entity statics inside a request run against the host that received it (WEB-0096).
/// </summary>
internal sealed class ReplicaIdentity(string name)
{
    /// <summary>The answer when the ambient provider belongs to no replica, or there is none.</summary>
    public const string Unknown = "(none)";

    public string Name { get; } = name;

    /// <summary>The replica whose provider the current flow resolves Entity statics through.</summary>
    public static string Serving()
        => (AppHost.Current?.GetService(typeof(ReplicaIdentity)) as ReplicaIdentity)?.Name ?? Unknown;
}
