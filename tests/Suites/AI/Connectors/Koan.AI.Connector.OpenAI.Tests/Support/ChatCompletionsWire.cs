using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Koan.AI.Connector.OpenAI.Tests.Support;

/// <summary>Builds chat-completions response bodies and stream chunks exactly as the OpenAI and GLM APIs shape them.</summary>
public static class ChatCompletionsWire
{
    /// <summary>A non-streaming completion whose assistant message carries <paramref name="content"/>.</summary>
    public static string Completion(string model, string content, int promptTokens, int completionTokens, string finishReason = "stop")
        => $$"""{"id":"chatcmpl-wire-1","object":"chat.completion","created":1764331200,"model":{{Quote(model)}},"choices":[{"index":0,"message":{"role":"assistant","content":{{Quote(content)}}},"finish_reason":{{Quote(finishReason)}}}],"usage":{"prompt_tokens":{{Int(promptTokens)}},"completion_tokens":{{Int(completionTokens)}},"total_tokens":{{Int(promptTokens + completionTokens)}}} }""";

    /// <summary>A non-streaming completion that asks for one function call (content null, finish_reason tool_calls).</summary>
    public static string ToolCall(string model, string callId, string functionName, string argumentsJson)
        => $$"""{"id":"chatcmpl-wire-2","object":"chat.completion","created":1764331200,"model":{{Quote(model)}},"choices":[{"index":0,"message":{"role":"assistant","content":null,"tool_calls":[{"id":{{Quote(callId)}},"type":"function","function":{"name":{{Quote(functionName)}},"arguments":{{Quote(argumentsJson)}}} }]},"finish_reason":"tool_calls"}],"usage":{"prompt_tokens":40,"completion_tokens":12,"total_tokens":52} }""";

    /// <summary>A stream chunk carrying the assistant role and no content (the first chunk both APIs send).</summary>
    public static string RoleChunk(string model)
        => $$"""{"id":"chatcmpl-wire-s","object":"chat.completion.chunk","created":1764331200,"model":{{Quote(model)}},"choices":[{"index":0,"delta":{"role":"assistant","content":""},"finish_reason":null}]}""";

    /// <summary>A stream chunk carrying one content delta.</summary>
    public static string DeltaChunk(string model, string delta)
        => $$"""{"id":"chatcmpl-wire-s","object":"chat.completion.chunk","created":1764331200,"model":{{Quote(model)}},"choices":[{"index":0,"delta":{"content":{{Quote(delta)}}},"finish_reason":null}]}""";

    /// <summary>The final stream chunk (finish_reason stop, empty delta).</summary>
    public static string StopChunk(string model)
        => $$"""{"id":"chatcmpl-wire-s","object":"chat.completion.chunk","created":1764331200,"model":{{Quote(model)}},"choices":[{"index":0,"delta":{},"finish_reason":"stop"}]}""";

    /// <summary>An embeddings answer with one vector per input, in input order.</summary>
    public static string Embeddings(string model, params float[][] vectors)
    {
        var builder = new StringBuilder("{\"object\":\"list\",\"data\":[");
        for (var i = 0; i < vectors.Length; i++)
        {
            if (i > 0)
            {
                builder.Append(',');
            }

            builder.Append("{\"object\":\"embedding\",\"index\":").Append(Int(i)).Append(",\"embedding\":[");
            builder.Append(string.Join(",", vectors[i].Select(static v => v.ToString("R", CultureInfo.InvariantCulture))));
            builder.Append("]}");
        }

        builder.Append("],\"model\":").Append(Quote(model)).Append(",\"usage\":{\"prompt_tokens\":4,\"total_tokens\":4}}");
        return builder.ToString();
    }

    private static string Quote(string value) => JsonSerializer.Serialize(value);

    private static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);
}
