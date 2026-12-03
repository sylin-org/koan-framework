using Koan.AI.Contracts.Models;
using System.Collections.Generic;
using System.ComponentModel;

namespace Koan.AI.Adapters.OpenAiWire;

/// <summary>
/// Provider-specific data for <see cref="OpenAiCompatibleAdapterBase"/>: labels, connection name, probe path, limits.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class OpenAiCompatibleAdapterProfile
{
    public required string Type { get; init; }
    public required string DisplayName { get; init; }
    public required string ProductLabel { get; init; }
    public string? HealthProbePath { get; init; }
    public bool ThrowOnEmptyEmbeddings { get; init; }
    public AiModelLimits DefaultLimits { get; init; } = AiModelLimits.Text;
    public string ConnectionStringName { get; init; } = "";
    public string ConfigurationSection { get; init; } = "";
}
