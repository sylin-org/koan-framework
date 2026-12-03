using Koan.Web.Auth.Extensions;
using Koan.Web.Auth.Infrastructure;
using Microsoft.AspNetCore.Authentication;

namespace Koan.Web.Auth.Hosting;

/// <summary>
/// What every provider's remote scheme has in common, whatever its protocol and handler: it signs in to the Koan
/// cookie, its callback is <c>/auth/{id}/callback</c>, its correlation cookie lives at the application root and adapts
/// to the front-channel scheme (WEB-0071, WEB-0078), it keeps no upstream token in the cookie, and a callback that
/// fails is answered by <see cref="SignInFailureReturn.Remote"/>. The seeded OIDC and OAuth schemes and a connector's own
/// handler apply it the same way; call it after the scheme's events are set.
/// </summary>
public static class RemoteScheme
{
    /// <summary>The callback path of provider <paramref name="providerId"/>.</summary>
    public static string CallbackPath(string providerId)
        => AuthConstants.Routes.Callback.Replace("{provider}", providerId, StringComparison.Ordinal);

    /// <summary>Applies the common policy to <paramref name="options"/> for provider <paramref name="providerId"/>.</summary>
    public static void Configure(string providerId, RemoteAuthenticationOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        ArgumentNullException.ThrowIfNull(options);
        options.SignInScheme = AuthenticationExtensions.CookieScheme;
        options.CallbackPath = CallbackPath(providerId);
        options.SaveTokens = false;
        options.CorrelationCookie = RequestSchemeAdaptiveCookieBuilder.Wrap(options.CorrelationCookie);
        options.Events ??= new RemoteAuthenticationEvents();
        options.Events.OnRemoteFailure = SignInFailureReturn.Remote;
    }
}
