namespace Koan.AI.Contracts.Models;

/// <summary>One model a provider serves: an entry of the layer's catalog (Ai§4).</summary>
public record AiModelDescriptor
{
    public string Name { get; init; } = "";
    public string? Family { get; init; }
    public string AdapterId { get; init; } = "";
    public string AdapterType { get; init; } = "";

    /// <summary>Other names the provider accepts for this model.</summary>
    public IReadOnlyList<string> Aliases { get; init; } = [];

    /// <summary>What this model can take and give, or null when the provider does not say: the layer then answers
    /// from the profile's default limits.</summary>
    public AiModelLimits? Limits { get; init; }
}
