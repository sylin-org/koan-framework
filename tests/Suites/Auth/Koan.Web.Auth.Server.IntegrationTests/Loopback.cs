using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Koan.Web.Auth.Server.IntegrationTests;

/// <summary>
/// How an auth fixture's real Kestrel host takes a loopback port (R102). A host binds port 0 and the fixture reads the
/// port the operating system gave it after the host starts, so no other process can take the port between a probe and
/// the bind.
/// </summary>
internal static class Loopback
{
    /// <summary>The address a host listens on when it lets the operating system choose the port.</summary>
    public const string Any = "http://127.0.0.1:0";

    /// <summary>The port a started host is bound to.</summary>
    public static int PortOf(IHost host)
    {
        var addresses = host.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses
            ?? throw new InvalidOperationException("The host exposes no server addresses.");
        return new Uri(addresses.First()).Port;
    }
}
