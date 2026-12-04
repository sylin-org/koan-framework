using Koan.AI.Adapters.OpenAiWire;
using Koan.AI.Connector.LMStudio.Infrastructure;

namespace Koan.AI.Connector.LMStudio;

/// <summary>
/// LM Studio on the OpenAI wire (Ai§2): its labels, its placement (<c>Koan:Ai:LMStudio:Endpoints</c> or
/// <c>ConnectionStrings:LMStudio</c>), and its limits. Its probe asks <c>v1/models</c>; the wire does the rest.
/// </summary>
internal static class LMStudioDialect
{
    public static OpenAiWireDialect Row { get; } = OpenAiWireDialect.Local(
        Constants.Adapter.Type, "LM Studio AI Provider", "LM Studio", Constants.Section, "LMStudio") with
    {
        // json_schema is constrained natively. The wire sends tools natively (IToolCalls), but whether a model calls
        // them depends on the model LM Studio loaded, so CallsTools is not claimed.
        DefaultLimits = new() { Constrains = true }
    };
}
