using System.Linq;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Koan.Web.Auth.Integration.Tests;

/// <summary>
/// A real Kestrel host binds port 0 and the operating system hands it a free port at bind time, so two hosts started
/// at once never claim the same port. The address is read back once the host has started.
/// </summary>
internal static class Loopback
{
    public const string AnyPort = "http://127.0.0.1:0";

    /// <summary>The address <paramref name="host"/> bound, without a trailing slash.</summary>
    public static string Address(IHost host)
        => host.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single().TrimEnd('/');
}
