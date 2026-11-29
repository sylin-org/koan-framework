using Koan.AI.Connector.OpenAI.Tests.Support;

namespace Koan.AI.Connector.OpenAI.Tests;

/// <summary>The shared wire cells for provider <c>glm</c> (<c>/api/paas/v4/...</c>, json_object, GLM_API_KEY).</summary>
public sealed class GlmWireConformanceSpec : OpenAiCompatibleWireSpecs
{
    protected override WireProfile Profile => GlmWireProfile.Instance;
}
