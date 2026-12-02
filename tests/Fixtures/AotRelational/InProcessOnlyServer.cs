using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http.Features;

namespace AotRelational;

/// <summary>
/// A server that listens on nothing. The web host still builds its whole request pipeline at start, which
/// <c>KoanWebPipeline</c> captures and answers in process (ARCH-0144), so the published binary proves the HTTP surface
/// without opening a socket or contending for a port.
/// </summary>
internal sealed class InProcessOnlyServer : IServer
{
    public IFeatureCollection Features { get; } = new FeatureCollection();

    public Task StartAsync<TContext>(IHttpApplication<TContext> application, CancellationToken cancellationToken)
        where TContext : notnull
        => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public void Dispose()
    {
    }
}
