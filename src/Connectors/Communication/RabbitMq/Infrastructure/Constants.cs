namespace Koan.Communication.Connector.RabbitMq.Infrastructure;

internal static class Constants
{
    internal const string ProviderId = "rabbitmq";
    internal const string ProjectReference = "Koan.Communication.Connector.RabbitMq";
    internal const string PackageReference = "Sylin.Koan.Communication.Connector.RabbitMq";

    internal static class Configuration
    {
        internal const string Section = "Koan:Communication:RabbitMq";
        internal const string ConnectionStringName = "RabbitMq";
        internal const string ConnectionStringPassword = "ConnectionStrings:RabbitMq (password)";
        internal const string Prefetch = Section + ":Prefetch";
        internal const string PublishTimeout = Section + ":PublishTimeout";
        internal const string MaxMessageBytes = Section + ":MaxMessageBytes";
        internal const string Password = Section + ":Password";
    }

    internal static class Broker
    {
        internal const string ServiceName = "rabbitmq";

        /// <summary>The code the failure map reads from a mandatory publication the broker returned unrouted.</summary>
        internal const string ReturnedCode = "returned";
        internal const string ContainerImage = "rabbitmq";
        internal const string ContainerTag = "4.3.2-management";
        internal const int AmqpPort = 5672;
        internal const int ManagementPort = 15672;

        /// <summary>The longest exchange, queue or routing-key name AMQP 0-9-1 carries (a short string).</summary>
        internal const int MaxNameBytes = 255;

        /// <summary>The quorum queue's count of a message's earlier returns.</summary>
        internal const string DeliveryCountHeader = "x-delivery-count";

        /// <summary>
        /// Publications that await their broker confirms at once, with no delay; as many more wait until a confirm
        /// settles, and one beyond those is refused. The adapter's confirm window holds each permit until the confirm
        /// settles.
        /// </summary>
        internal const int OutstandingConfirms = 128;

        /// <summary>RabbitMQ 4's default <c>max_message_size</c>.</summary>
        internal const int DefaultMaxMessageBytes = 16 * 1024 * 1024;
        internal const string ContentType = "application/vnd.koan.communication+json;v=2";
        internal const string MessageTypePrefix = "koan.communication";
        internal const string MessageGeneration = "v2";
        internal static readonly TimeSpan NetworkRecoveryInterval = TimeSpan.FromSeconds(5);

        internal static class QueueArguments
        {
            internal const string Type = "x-queue-type";
            internal const string Quorum = "quorum";
            internal const string DeliveryLimit = "x-delivery-limit";
            internal const string DeadLetterExchange = "x-dead-letter-exchange";
            internal const string DeadLetterRoutingKey = "x-dead-letter-routing-key";
            internal const string DeadLetterStrategy = "x-dead-letter-strategy";
            internal const string AtLeastOnce = "at-least-once";
            internal const string Overflow = "x-overflow";
            internal const string RejectPublish = "reject-publish";
        }
    }
}
