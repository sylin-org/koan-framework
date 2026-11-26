using System;
using System.Text.Json;
using Koan.Cache.Adapter.Redis.Stores;
using Koan.Core.Json;
using StackExchange.Redis;

namespace Koan.Cache.Adapter.Redis.Serialization;

internal static class RedisCacheJsonConverter
{
    public static RedisValue SerializeEnvelope(RedisCacheEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return JsonSerializer.Serialize(envelope, JsonDefaults.Options);
    }

    public static RedisCacheEnvelope DeserializeEnvelope(RedisValue value)
    {
        if (!value.HasValue)
            throw new InvalidOperationException("Redis cache entry was missing payload.");

        var json = value.ToString();
        if (string.IsNullOrWhiteSpace(json))
            throw new InvalidOperationException("Redis cache entry payload was empty.");

        var envelope = JsonSerializer.Deserialize<RedisCacheEnvelope>(json, JsonDefaults.Options);
        return envelope ?? throw new InvalidOperationException("Unable to deserialize Redis cache envelope.");
    }
}
