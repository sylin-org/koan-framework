using System.Text;
using System.Text.Json;
using Koan.AI.Contracts.Models;

namespace Koan.AI.Adapters;

/// <summary>
/// The instructed fallbacks (Ai§5 T9), for a transport that has no native tool calls or no native schema: the tool
/// envelope the model is told to answer with and the one parser that reads it back, the schema instruction, and the
/// JSON read out of a text answer.
/// </summary>
public static class AiInstructed
{
    /// <summary>The JSON Schema of the tool envelope, for a transport that can constrain its answer to a schema.</summary>
    public const string ToolEnvelopeSchema = """
        {
          "type": "object",
          "properties": {
            "tool_calls": {
              "type": "array",
              "items": {
                "type": "object",
                "properties": {
                  "name": { "type": "string" },
                  "arguments_json": { "type": "string" }
                },
                "required": ["name", "arguments_json"],
                "additionalProperties": false
              }
            },
            "text": { "type": "string" }
          },
          "required": ["tool_calls", "text"],
          "additionalProperties": false
        }
        """;

    /// <summary>The directive that tells the model the host runs its tools and how to ask for them: system text.</summary>
    public const string ToolDirective =
        "RUNTIME TOOL BRIDGE: Native CLI/API tool_use blocks are disabled in this subprocess runtime (invoking native tools will fail with 'No such tool available'). " +
        "Host-managed data and domain actions are executed by the host application between turns. " +
        "When you need one or more host actions, respond ONLY with the JSON envelope populating \"tool_calls\" (you may batch multiple independent actions in a single turn; set each item's \"arguments_json\" to a JSON-serialized object string such as \"{}\") and set \"text\" to \"\". " +
        "Once [tool:...] results give you enough facts, return \"tool_calls\": [] and write your complete answer in \"text\".";

    /// <summary>The tools the host runs, each with its parameters; with <paramref name="withSchema"/>, followed by the
    /// envelope's schema, for a transport that cannot enforce it.</summary>
    public static string ToolCatalog(IReadOnlyList<AiToolDefinition> tools, bool withSchema = false)
    {
        ArgumentNullException.ThrowIfNull(tools);
        var catalog = new StringBuilder()
            .Append("Host-managed actions (request via the JSON tool_calls array ONLY — NEVER invoke as native runtime tools):\n");
        foreach (var tool in tools)
        {
            catalog.Append("- ").Append(tool.Name);
            if (!string.IsNullOrWhiteSpace(tool.Description)) catalog.Append(": ").Append(tool.Description);
            if (!string.IsNullOrWhiteSpace(tool.ParametersSchema)) catalog.Append(" | parameters: ").Append(tool.ParametersSchema);
            catalog.Append('\n');
        }

        if (withSchema)
        {
            catalog.Append("Respond ONLY with valid JSON matching this envelope schema (populate tool_calls when requesting host actions, otherwise set tool_calls to [] and populate text):\n")
                .Append(ToolEnvelopeSchema).Append('\n');
        }

        return catalog.ToString().Trim();
    }

    /// <summary>The instruction to answer as JSON conforming to <paramref name="schema"/>.</summary>
    public static string Schema(JsonElement schema, string? name = null)
    {
        var instruction = new StringBuilder("[output_schema]\n");
        if (!string.IsNullOrWhiteSpace(name)) instruction.Append("Schema name: ").Append(name).Append('\n');
        return instruction
            .Append("Respond ONLY with valid JSON conforming to the following JSON Schema (no markdown fences or extra commentary):\n")
            .Append(schema.GetRawText())
            .ToString();
    }

    /// <summary>The instruction to answer as JSON, when <paramref name="options"/> ask for JSON mode (<c>json</c> or
    /// <c>json_object</c>) and name no schema; else null. For a transport that has no JSON mode of its own.</summary>
    public static string? JsonMode(AiPromptOptions? options)
        => options is { ResponseSchema: null, ResponseFormat: { } format } &&
           (format.Equals("json", StringComparison.OrdinalIgnoreCase) || format.Equals("json_object", StringComparison.OrdinalIgnoreCase))
            ? "Respond ONLY with valid JSON."
            : null;

    /// <summary>
    /// Reads a tool envelope from <paramref name="answer"/>: <c>{"tool_calls":[{"id"?,"name","arguments":{...}}]}</c>
    /// or <c>{"tool_calls":[{"name","arguments_json":"..."}],"text":"..."}</c>, fenced or after prose. True when the
    /// answer is an envelope (it has <c>tool_calls</c> or <c>text</c>); <paramref name="calls"/> is null when it asks
    /// for none. A call without an id gets <c>call_N</c>; arguments that are absent read as <c>{}</c>.
    /// </summary>
    public static bool TryReadToolCalls(string? answer, out string text, out IReadOnlyList<AiToolCall>? calls)
    {
        text = answer ?? "";
        calls = null;
        var candidate = Json(answer);
        if (!candidate.StartsWith('{')) return false;

        try
        {
            using var document = JsonDocument.Parse(candidate);
            var root = document.RootElement;
            var hasCalls = TryGet(root, "tool_calls", out var list);
            var hasText = TryGet(root, "text", out var said);
            if (!hasCalls && !hasText) return false;

            var read = new List<AiToolCall>();
            if (hasCalls && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in list.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object ||
                        !TryGet(item, "name", out var name) || name.ValueKind != JsonValueKind.String ||
                        string.IsNullOrWhiteSpace(name.GetString()))
                    {
                        continue;
                    }

                    var id = TryGet(item, "id", out var named) && named.ValueKind == JsonValueKind.String ? named.GetString() : null;
                    var arguments = TryGet(item, "arguments_json", out var raw) || TryGet(item, "arguments", out raw)
                        ? Arguments(raw)
                        : "{}";
                    read.Add(new AiToolCall
                    {
                        Id = string.IsNullOrWhiteSpace(id) ? $"call_{read.Count + 1}" : id,
                        Name = name.GetString()!,
                        ArgumentsJson = arguments
                    });
                }
            }

            text = hasText && said.ValueKind == JsonValueKind.String ? said.GetString() ?? "" : "";
            calls = read.Count > 0 ? read : null;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>The JSON in a text answer: without markdown fences, and from the first <c>{</c> to the last <c>}</c>
    /// when prose surrounds it; the cleaned text when no object is found; empty for a blank answer.</summary>
    public static string Json(string? answer)
    {
        if (string.IsNullOrWhiteSpace(answer)) return "";

        var cleaned = AiShape.StripCodeFences(answer);
        if (cleaned.StartsWith('{') || cleaned.StartsWith('[')) return cleaned;

        var first = cleaned.IndexOf('{');
        var last = cleaned.LastIndexOf('}');
        return first >= 0 && last > first ? cleaned[first..(last + 1)].Trim() : cleaned;
    }

    private static string Arguments(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => "{}",
        JsonValueKind.String => string.IsNullOrWhiteSpace(element.GetString()) ? "{}" : element.GetString()!,
        _ => element.GetRawText()
    };

    private static bool TryGet(JsonElement element, string name, out JsonElement value)
    {
        if (element.TryGetProperty(name, out value)) return true;
        foreach (var property in element.EnumerateObject())
        {
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }
}
