using Koan.AI.Resilience;
using Koan.Core.Http;
using Koan.Core.Security;

namespace Koan.Tests.AI.Unit.Support;

/// <summary>
/// A connector's own <see cref="AdapterHttp"/> (its profile and route, as its <c>CreateHttp</c> binds them) over a
/// scripted transport, so a spec drives the real retry, credential and failure pipeline without a socket. The transport
/// is borrowed: disposing the client does not dispose it.
/// </summary>
internal static class ScriptedAdapterHttp
{
    /// <summary>Rebinds <paramref name="bound"/>'s profile and route over <paramref name="transport"/>, with
    /// <paramref name="key"/> as the credential, and disposes <paramref name="bound"/>.</summary>
    public static AdapterHttp Over(AdapterHttp bound, HttpMessageHandler transport, string? key)
    {
        using (bound)
        {
            return AdapterHttp.Create(
                bound.Profile,
                bound.Route,
                string.IsNullOrWhiteSpace(key) ? null : new Secret(key),
                TimeProvider.System,
                new Borrowed(transport));
        }
    }

    /// <summary>The connector's default retry policy.</summary>
    public static AiRetryOptions Retry => new();

    private sealed class Borrowed(HttpMessageHandler inner) : HttpMessageHandler
    {
        private readonly HttpMessageInvoker _invoker = new(inner, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => _invoker.SendAsync(request, cancellationToken);
    }
}
