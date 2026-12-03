namespace Koan.AI.Contracts.Models;

/// <summary>
/// The sampling settings a model accepts (Ai§4 limits). The layer drops a setting the model does not accept and
/// records it on the step's receipt.
/// </summary>
[Flags]
public enum AiSampling
{
    /// <summary>The model accepts none of them.</summary>
    None = 0,

    /// <summary><c>temperature</c>.</summary>
    Temperature = 1,

    /// <summary><c>top_p</c>.</summary>
    TopP = 2,

    /// <summary><c>top_k</c>.</summary>
    TopK = 4,

    /// <summary>A seed for repeatable sampling.</summary>
    Seed = 8,

    /// <summary>Stop sequences.</summary>
    Stop = 16,

    /// <summary>Every setting.</summary>
    All = Temperature | TopP | TopK | Seed | Stop
}
