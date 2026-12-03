namespace Koan.AI.Contracts.Models;

/// <summary>
/// What one model can take and give (Ai§4 limits, amended by consultant ruling 2026-12-03): data an adapter states once,
/// never code. The layer answers every limit question from it (<see cref="Koan.AI.Limits.AiLimits"/>), with no I/O.
/// </summary>
public sealed record AiModelLimits
{
    /// <summary>A model that takes nothing beyond text and accepts every sampling setting.</summary>
    public static AiModelLimits Text { get; } = new();

    /// <summary>Takes images.</summary>
    public bool Sees { get; init; }

    /// <summary>Takes audio.</summary>
    public bool Hears { get; init; }

    /// <summary>Takes PDF documents.</summary>
    public bool Reads { get; init; }

    /// <summary>The most output tokens it returns, or null when not stated.</summary>
    public int? MaxOutput { get; init; }

    /// <summary>The sampling settings it accepts.</summary>
    public AiSampling Sampling { get; init; } = AiSampling.All;

    /// <summary>Calls tools natively; meaningful on a provider that implements <c>IToolCalls</c>.</summary>
    public bool CallsTools { get; init; }

    /// <summary>Constrains its answer to a JSON schema natively; meaningful on a provider that implements
    /// <c>INativeSchema</c>.</summary>
    public bool Constrains { get; init; }

    /// <summary>The embedding dimension, or null when not stated.</summary>
    public int? Dimension { get; init; }

    /// <summary>The most inputs one embedding call takes, or null when not stated.</summary>
    public int? MaxBatch { get; init; }

    /// <summary>The image sizes it produces (<c>1024x1024</c>), or empty when not stated.</summary>
    public IReadOnlyList<string> Sizes { get; init; } = [];
}
