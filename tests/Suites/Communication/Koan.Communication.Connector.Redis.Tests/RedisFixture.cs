using Testcontainers.Redis;

namespace Koan.Communication.Connector.Redis.Tests;

public sealed class RedisFixture : IAsyncLifetime
{
    private RedisContainer? _container;

    public string ConnectionString => _container?.GetConnectionString()
        ?? throw new InvalidOperationException("The Redis test container has not started.");

    public async ValueTask InitializeAsync()
    {
        _container = new RedisBuilder("redis:8.8.0-alpine").Build();
        await _container.StartAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null) await _container.DisposeAsync().ConfigureAwait(false);
    }
}
