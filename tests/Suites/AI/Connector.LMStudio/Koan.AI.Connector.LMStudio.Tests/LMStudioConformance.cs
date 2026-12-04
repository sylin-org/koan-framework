namespace Koan.AI.Connector.LMStudio.Tests;

/// <summary>
/// The AI family's conformance class on the layer's OpenAI wire, through LM Studio: the adapter is pointed at a loopback
/// port by its configured endpoint and given its key, its probe asks the model listing, and it inherits core's specs
/// and the family's capability specs.
/// </summary>
public sealed class LMStudioConformance : OpenAiWireConformance
{
    /// <inheritdoc />
    protected override string Section => "Koan:Ai:LMStudio";

    /// <inheritdoc />
    protected override string Provider => "lmstudio";
}
