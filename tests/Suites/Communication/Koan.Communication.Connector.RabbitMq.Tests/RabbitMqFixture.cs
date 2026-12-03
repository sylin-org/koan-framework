using Testcontainers.RabbitMq;

namespace Koan.Communication.Connector.RabbitMq.Tests;

public sealed class RabbitMqFixture : IAsyncLifetime
{
    private RabbitMqContainer? _container;

    public string ConnectionString => _container?.GetConnectionString()
        ?? throw new InvalidOperationException("The RabbitMQ test container has not started.");

    public async ValueTask InitializeAsync()
    {
        _container = new RabbitMqBuilder("rabbitmq:4.3.2-alpine").Build();
        var ct = TestContext.Current.CancellationToken;
        await _container.StartAsync(ct).ConfigureAwait(false);
        // Every kit host is its own mesh and leaves its durable quorum queues behind; one broker holding thousands of
        // them slows until it refuses declarations. A queue unused for 20 s (its host gone) is deleted.
        var policy = await _container.ExecAsync(
            ["rabbitmqctl", "set_policy", "koan-tests-expire", ".*", "{\"expires\":20000}", "--apply-to", "queues"], ct)
            .ConfigureAwait(false);
        if (policy.ExitCode != 0) throw new InvalidOperationException("Could not set the queue expiry policy: " + policy.Stderr);
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null) await _container.DisposeAsync().ConfigureAwait(false);
    }
}
