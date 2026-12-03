using Koan.Communication.AdapterSurface;

namespace Koan.Communication.Connector.RabbitMq.Tests;

/// <summary>RabbitMQ against the shared messaging conformance and core's, on a broker in a container.</summary>
public sealed class RabbitMqConformance(RabbitMqFixture rabbit)
    : CommunicationAdapterConformance, IClassFixture<RabbitMqFixture>
{
    protected override string AdapterId => "rabbitmq";

    protected override string AssuranceName => "durably-acknowledged";

    protected override KoanIntegrationHost.Builder Prepare(KoanIntegrationHost.Builder host)
        => host.WithSetting("ConnectionStrings:RabbitMq", rabbit.ConnectionString);

    /// <summary>Points the node at <paramref name="port"/> on loopback with <paramref name="credential"/> as its password.</summary>
    protected override void Configure(KoanIntegrationHost.Builder host, int port, string credential)
        => host.WithSetting("ConnectionStrings:RabbitMq", $"amqp://probe:{credential}@127.0.0.1:{port}/");
}
