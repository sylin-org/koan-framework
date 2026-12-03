using Koan.Testing;
using Koan.Testing.Integration;

namespace Koan.Web.Auth.Atproto.Tests;

/// <summary>
/// The core layer's conformance class on the AT Protocol provider's node (<c>auth:atproto</c>). AT Protocol signs in as
/// a public client and resolves each person's server at sign-in, so the node has no probe and passes the probe specs;
/// the client secret slot every provider's node declares is handed the fixture's credential, which
/// <c>SecretRedaction</c> then holds the node to and looks for everywhere it must not appear.
/// </summary>
public sealed class AtprotoConformance : AdapterConformance
{
    protected override string Node => "auth:atproto";

    protected override void Configure(KoanIntegrationHost.Builder host, int port, string credential)
        => host.WithSetting("Koan:Web:Auth:Providers:atproto:ClientSecret", credential);
}
