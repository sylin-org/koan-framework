using System.Net;
using System.Net.Sockets;
using DotNet.Testcontainers.Containers;

namespace Koan.Data.VectorAdapterSurface.TestKit;

/// <summary>
/// Starts an engine container on a host port it keeps for its whole life (R102). A vector engine's restart spec stops
/// and starts the same container and asserts the endpoint did not move; Docker re-draws a dynamic host port on every
/// start, so the port has to be named up front. A port named up front can be taken by another process between the
/// moment it was chosen and the moment Docker binds it, so the start is retried on a fresh port when the bind reports
/// the port taken. The race is resolved at the bind, where it happens, rather than assumed away.
/// </summary>
public static class PinnedPort
{
    private const int Attempts = 5;

    /// <summary>Builds and starts the container on a host port, retrying with a new port when the bind loses the race.</summary>
    public static async Task<(TContainer Container, int Port)> Start<TContainer>(
        Func<int, TContainer> build, CancellationToken ct = default)
        where TContainer : IContainer
    {
        for (var attempt = 1; ; attempt++)
        {
            var port = Choose();
            var container = build(port);
            try
            {
                await container.StartAsync(ct).ConfigureAwait(false);
                return (container, port);
            }
            catch (Exception error) when (attempt < Attempts && Taken(error))
            {
                try { await container.DisposeAsync().ConfigureAwait(false); } catch { /* the failed start owns nothing to keep */ }
            }
        }
    }

    // A port the operating system hands out and releases again; it only names the port Docker is asked to claim.
    private static int Choose()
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
            var message = inner.Message;
            if (message.Contains("port is already allocated", StringComparison.OrdinalIgnoreCase)
                || message.Contains("address already in use", StringComparison.OrdinalIgnoreCase)
                || message.Contains("ports are not available", StringComparison.OrdinalIgnoreCase)
                || message.Contains("only one usage of each socket address", StringComparison.OrdinalIgnoreCase))
                return true;
            if (inner.InnerException is null) break;
        }
        return false;
    }
}
