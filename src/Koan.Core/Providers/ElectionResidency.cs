using Microsoft.Extensions.Configuration;
using CoreConstants = Koan.Core.Infrastructure.Constants;

namespace Koan.Core.Providers;

/// <summary>
/// The host's residency posture for automatic provider election, read once from <c>Koan:Election:Residency</c>.
/// <c>Durable</c>, the default, leaves each pillar's automatic law as it is. <c>Memory</c> elects a memory-resident
/// candidate first, when the host references one; a test host sets it. The posture shapes automatic election only: a
/// provider the configuration names is required exactly as before.
/// </summary>
/// <remarks>
/// It lives outside <c>Koan:Providers</c>, where <see cref="ProviderElections"/> reads every child as a pillar and would
/// take the value for a provider's alias.
/// </remarks>
public sealed class ElectionResidency
{
    /// <summary>The value that prefers a memory-resident candidate.</summary>
    public const string Memory = "Memory";

    /// <summary>The value, and the default, that leaves automatic election to each pillar's law.</summary>
    public const string Durable = "Durable";

    /// <summary>The configuration key.</summary>
    public const string Key = CoreConstants.Configuration.Election.Residency;

    /// <summary>The application default: no residency preference.</summary>
    public static ElectionResidency Default { get; } = new(prefersMemory: false);

    private static readonly ElectionResidency MemoryResident = new(prefersMemory: true);

    private ElectionResidency(bool prefersMemory) => PrefersMemory = prefersMemory;

    /// <summary>True when automatic election takes a memory-resident candidate before any other.</summary>
    public bool PrefersMemory { get; }

    /// <summary>Reads the posture. An unknown value is refused, so a misspelt posture never passes as the default.</summary>
    public static ElectionResidency From(IConfiguration? configuration)
    {
        var value = configuration?[Key]?.Trim();
        if (string.IsNullOrEmpty(value) || string.Equals(value, Durable, StringComparison.OrdinalIgnoreCase)) return Default;
        if (string.Equals(value, Memory, StringComparison.OrdinalIgnoreCase)) return MemoryResident;
        throw new InvalidOperationException(
            $"'{Key}' is '{value}'. Use '{Memory}' to prefer a memory-resident provider, or '{Durable}' (the default).");
    }
}
