using Koan.AI.Connector.OpenAI.Tests.Support;

namespace Koan.AI.Connector.OpenAI.Tests;

/// <summary>The shared wire cells for provider <c>openai</c> (<c>/v1/...</c>, strict json_schema, OPENAI_API_KEY).</summary>
public sealed class OpenAiWireConformanceSpec : OpenAiCompatibleWireSpecs
{
    protected override WireProfile Profile => OpenAiWireProfile.Instance;
}
