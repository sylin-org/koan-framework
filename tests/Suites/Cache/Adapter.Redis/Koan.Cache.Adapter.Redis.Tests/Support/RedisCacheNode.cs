using System;
using System.Threading;
using System.Threading.Tasks;
using Koan.Core;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Cache.Adapter.Redis.Tests.Support;

/// <summary>
/// A single Koan "cache node" — equivalent to one ASP.NET Core process in a multi-instance
/// deployment. Wires up Memory L1, Redis L2, and the Redis broadcast connector through the real
/// <c>AddKoan()</c> bootstrap path.
/// </summary>
/// <remarks>
/// <para>
/// Rides <see cref="KoanIntegrationHost"/> (the ARCH-0079 canon helper) for host wiring.
/// This is intentionally the same reflective bootstrap path applications use; the cornerstone
/// proves the capability appears from references without test-only registration code.
/// </para>
/// <para>
/// Tests build two nodes of one application on the same Redis container to simulate a real
/// multi-instance cluster sharing one L2 and one mesh; the application code is the mesh.
/// </para>
/// </remarks>
internal sealed class RedisCacheNode : IAsyncDisposable
{
    private readonly IntegrationHost _host;

    private RedisCacheNode(IntegrationHost host)
    {
        _host = host;
    }

    public IServiceProvider Provider => _host.Services;

    public static async Task<RedisCacheNode> Start(
        string connectionString,
        string application,
        CancellationToken ct)
    {
        var host = await KoanIntegrationHost.Configure()
            .WithSetting("ConnectionStrings:Redis", connectionString)
            .WithSetting("Koan:Redis:DisableAutoDetection", "true")
            // Nodes of one application share names; another application on the same Redis shares none.
            .WithSetting("Koan:Application:Code", application)
            .ConfigureServices(services =>
            {
                services.AddLogging();
                services.AddKoan();
            })
            .Start(ct)
            .ConfigureAwait(false);

        return new RedisCacheNode(host);
    }

    public ValueTask DisposeAsync() => _host.DisposeAsync();
}
