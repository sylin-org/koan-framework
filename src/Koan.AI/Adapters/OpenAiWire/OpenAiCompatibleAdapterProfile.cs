using System.Collections.Generic;
using System.ComponentModel;

namespace Koan.AI.Adapters.OpenAiWire;

/// <summary>
/// Provider-specific behavioral profile for <see cref="OpenAiCompatibleAdapterBase"/>
/// and <see cref="OpenAiCompatibleProviderContributor{TAdapter, TOptions}"/>.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class OpenAiCompatibleAdapterProfile
{
    public required string Type { get; init; }
    public required string DisplayName { get; init; }
    public required string ProductLabel { get; init; }
    public string? HealthProbePath { get; init; }
    public bool GateChatAndEmbedOnReadiness { get; init; }
    public bool ThrowOnEmptyEmbeddings { get; init; }
    public required IReadOnlySet<string> Capabilities { get; init; }
    public string ConnectionStringName { get; init; } = "";
    public string ConfigurationSection { get; init; } = "";
}
