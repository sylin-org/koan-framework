using Koan.AI.Adapters.OpenAiWire;
using Koan.AI.Connector.LlamaCpp.Infrastructure;

namespace Koan.AI.Connector.LlamaCpp;

/// <summary>
/// llama.cpp's <c>llama-server</c> on the OpenAI wire (Ai§2): its labels, its placement
/// (<c>Koan:Ai:LlamaCpp:Endpoints</c> or <c>ConnectionStrings:LlamaCpp</c>), <c>/health</c> as its probe, and its
/// limits. Its model list reports each model's embedding length, which the catalog states.
/// </summary>
internal static class LlamaCppDialect
{
    public static OpenAiWireDialect Row { get; } = OpenAiWireDialect.Local(
        Constants.Adapter.Type, "llama.cpp (llama-server) AI Provider", "llama.cpp", Constants.Section, "LlamaCpp") with
    {
        ProbePath = "health",
        // json_schema is constrained by its grammar. The wire sends tools natively (IToolCalls), but llama-server
        // calls them only with a tool-aware chat template (--jinja), so CallsTools is not claimed.
        DefaultLimits = new() { Constrains = true }
    };
}
