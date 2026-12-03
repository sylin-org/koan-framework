using System.ComponentModel;
using Koan.Core.Nodes;
using Koan.Web.Auth.Options;

namespace Koan.Web.Auth.Providers;

/// <summary>
/// A capability an <see cref="IAuthProtocol"/> declares by implementing it: a readiness its provider's node asks for when
/// its scheme is checked (<c>auth.scheme</c>), for what composition cannot see — state the host reads only once it
/// runs. The node takes the verdict returned; null means the protocol is ready.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IAuthProtocolReadiness
{
    /// <summary>
    /// The provider's readiness now: null when ready, otherwise the verdict its node takes, with the correction. Never
    /// throws for a configuration it refuses.
    /// </summary>
    ValueTask<StepVerdict?> Ready(string providerId, ProviderOptions options, IServiceProvider services);
}
