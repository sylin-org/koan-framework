using System.Linq;
using System.Net;
using System.Net.Sockets;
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

    /// <summary>
    /// Starts a host whose configuration holds its own address. <paramref name="build"/> is given a port to name; when
    /// the bind reports the port taken, a fresh port is tried, up to five times.
    /// </summary>
    public static async Task<(IHost Host, int Port)> StartNamingItsAddress(Func<int, IHost> build, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            var port = Reserve();
            var host = build(port);
            try
            {
                await host.StartAsync(ct);
                return (host, port);
            }
            catch (Exception error) when (attempt < 5 && Taken(error))
            {
                host.Dispose();
            }
        }
    }

    // A port the operating system hands out and releases again. It is only a name for the host to claim; a taken port is
    // retried above, never assumed free.
    private static int Reserve()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try { return ((IPEndPoint)listener.LocalEndpoint).Port; }
        finally { listener.Stop(); }
    }

    private static bool Taken(Exception error)
    {
        for (var inner = error; inner is not null; inner = inner.InnerException!)
        {
            if (inner is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse }) return true;
            if (inner.Message.Contains("address already in use", StringComparison.OrdinalIgnoreCase)) return true;
            if (inner.InnerException is null) break;
        }
        return false;
    }
}
