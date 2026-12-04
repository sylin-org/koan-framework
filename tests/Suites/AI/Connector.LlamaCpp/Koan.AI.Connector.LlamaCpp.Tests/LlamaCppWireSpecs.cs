namespace Koan.AI.Connector.LlamaCpp.Tests;

/// <summary>The OpenAI wire's shared cells for llama.cpp, on the client its node binds.</summary>
public sealed class LlamaCppWireSpecs : OpenAiCompatibleWireSpecs
{
    protected override WireProfile Profile { get; } = new LlamaCppWireProfile();

    private sealed class LlamaCppWireProfile : LocalWireProfile
    {
        public override string ProviderId => "llamacpp";
        public override string ConfigurationSection => "Koan:Ai:LlamaCpp";
        public override string? ProbePath => "/health";
    }
}
