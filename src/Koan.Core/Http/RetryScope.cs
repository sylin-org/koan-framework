namespace Koan.Core.Http;

/// <summary>
/// Whether an HTTP call may be sent again after a transient failure (ARCH-0151, core layer 5.5). A call that states no
/// scope takes the default for its verb: <c>GET</c> and <c>HEAD</c> are <see cref="Safe"/>, every other verb is
/// <see cref="Never"/>.
/// </summary>
public enum RetryScope
{
    /// <summary>Repeating the call changes nothing on the server: a read, an inference, a search. It is retried on a
    /// connection failure, 408, 429, 5xx and 529, within the profile's attempt count.</summary>
    Safe,

    /// <summary>The call is sent once, whatever happens.</summary>
    Never
}
