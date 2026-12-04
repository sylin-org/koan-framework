using Koan.AI.Adapters.OpenAiWire;
using Koan.AI.Connector.OpenAI.Infrastructure;
using Koan.AI.Connector.OpenAI.Options;

namespace Koan.AI.Connector.OpenAI;

/// <summary>
/// OpenAI on the OpenAI wire (Ai§2): its labels, its account headers, <c>reasoning_effort</c>, the reasoning models
/// that refuse sampling settings, its limits and the vector lengths it documents. Its routes are the wire's defaults.
/// </summary>
internal static class OpenAiDialect
{
    public static OpenAiWireDialect Row(OpenAiOptions options) => new()
    {
        Id = Constants.Adapter.Type,
        Name = Constants.Adapter.AdapterName,
        ProductLabel = Constants.Adapter.ProductLabel,
        Section = Constants.Section,
        SetupHint = Constants.Adapter.SetupHint,
        SendsReasoningEffort = true,
        SamplingRestricted = ["o1", "o3", "o4"],
        Headers = AccountHeaders(options),
        // /v1/embeddings takes at most 2048 inputs.
        DefaultLimits = new() { Sees = true, Hears = true, Reads = true, CallsTools = true, Constrains = true, MaxBatch = 2048 },
        Dimensions = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["text-embedding-3-large"] = 3072,
            ["text-embedding-3-small"] = 1536,
            ["text-embedding-ada-002"] = 1536
        }
    };

    private static Dictionary<string, string> AccountHeaders(OpenAiOptions options)
    {
        var headers = new Dictionary<string, string>();
        if (!string.IsNullOrWhiteSpace(options.Organization)) headers[Constants.Headers.Organization] = options.Organization.Trim();
        if (!string.IsNullOrWhiteSpace(options.Project)) headers[Constants.Headers.Project] = options.Project.Trim();
        return headers;
    }
}
