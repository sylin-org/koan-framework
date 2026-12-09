using Koan.Communication.AdapterSurface;
using Koan.Communication.Connector.RabbitMq.Tests;

namespace Koan.Communication.Connector.RabbitMq.Saturation;

/// <summary>RabbitMq at real size (TEST-0004 Saturation tier): the shared kit's burst specs on a broker in a container.</summary>
public sealed class RabbitMqSaturation(RabbitMqFixture fixture)
    : CommunicationAdapterSaturation, IClassFixture<RabbitMqFixture>
{
    protected override string AdapterId => "rabbitmq";

    protected override KoanIntegrationHost.Builder Prepare(KoanIntegrationHost.Builder host)
        => host.WithSetting("ConnectionStrings:RabbitMq", fixture.ConnectionString);
}
