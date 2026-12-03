namespace Koan.Communication.Connector.Redis;

/// <summary>Settings of the Redis broadcast provider; the Redis endpoint is the shared backend's.</summary>
public sealed class RedisCommunicationOptions
{
    /// <summary>The most bytes of broadcasts one bound queue holds while its handler catches up.</summary>
    public long BacklogBytes { get; set; } = 16L * 1024 * 1024;
}
