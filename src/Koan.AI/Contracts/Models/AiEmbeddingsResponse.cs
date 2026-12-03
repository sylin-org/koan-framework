namespace Koan.AI.Contracts.Models;

public record AiEmbeddingsResponse
{
    public List<float[]> Vectors { get; init; } = new();
    public string? Model { get; init; }
    public int? Dimension { get; init; }

    /// <summary>The input tokens the provider counted, when it reports them (Ai§3 Usage).</summary>
    public int? TokensIn { get; init; }
}