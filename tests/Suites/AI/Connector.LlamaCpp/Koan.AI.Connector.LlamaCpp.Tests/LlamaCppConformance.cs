namespace Koan.AI.Connector.LlamaCpp.Tests;

/// <summary>
/// The AI family's conformance class on the layer's OpenAI wire, through llama.cpp: the adapter is pointed at a loopback
/// port by its configured endpoint and given its key, its probe asks <c>/health</c>, and it inherits core's specs and
/// the family's capability specs.
/// </summary>
public sealed class LlamaCppConformance : OpenAiWireConformance
{
    /// <inheritdoc />
    protected override string Section => "Koan:Ai:LlamaCpp";

    /// <inheritdoc />
    protected override string Provider => "llamacpp";

    /// <inheritdoc />
    protected override string? ProbePath => "/health";
}
