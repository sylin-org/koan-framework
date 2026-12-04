namespace Koan.AI.Connector.LMStudio.Tests;

/// <summary>The OpenAI wire's shared cells for LM Studio, on the client its node binds.</summary>
public sealed class LMStudioWireSpecs : OpenAiCompatibleWireSpecs
{
    protected override WireProfile Profile { get; } = new LMStudioWireProfile();

    private sealed class LMStudioWireProfile : LocalWireProfile
    {
        public override string ProviderId => "lmstudio";
        public override string ConfigurationSection => "Koan:Ai:LMStudio";
    }
}
