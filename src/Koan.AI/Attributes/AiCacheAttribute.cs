namespace Koan.AI;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class AiCacheAttribute : Attribute
{
    public AiCacheAttribute()
    {
    }

    public AiCacheAttribute(int seconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(seconds);
        Seconds = seconds;
    }

    /// <summary>Absolute TTL in seconds. Zero means no expiration. Defaults to 300 seconds.</summary>
    public int Seconds { get; set; } = 300;
}
