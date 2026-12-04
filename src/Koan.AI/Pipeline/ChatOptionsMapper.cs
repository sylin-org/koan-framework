using System.Collections.Generic;
using System.Text.Json;
using Koan.AI.Contracts.Models;
using Koan.AI.Limits;
using Koan.Core.Json;
using Microsoft.Extensions.AI;
using AiReasoningEffort = Koan.AI.Contracts.Options.AiReasoningEffort;

namespace Koan.AI.Pipeline;

internal static class ChatOptionsMapper
{
    private const string ProfileKey = "koan:ai:profile";
    private const string ThinkKey = "koan:ai:think";
    private const string EffortKey = "koan:ai:effort";
    private const string ThinkingBudgetTokensKey = "koan:ai:thinking-budget-tokens";
    private const string RouteSourceKey = "koan:ai:route:source";
    private const string LegacyRouteAdapterKey = "koan:ai:route:adapter";
    private const string RoutePolicyKey = "koan:ai:route:policy";
    private const string RouteStickyKey = "koan:ai:route:sticky";
    private const string ContextTagsKey = "koan:ai:context:tags";
    private const string ContextGroundingKey = "koan:ai:context:grounding";
    private const string ResponseSchemaKey = "koan:ai:response-schema";
    private const string ResponseSchemaNameKey = "koan:ai:response-schema-name";

    public static ChatOptions CreateChatOptions(AiChatRequest request)
    {
        var options = new ChatOptions
        {
            ModelId = request.Model,
        };

        ApplyPromptOptions(options, request.Options);
        ApplyTools(options, request.Tools);
        ApplyRouteHints(options, request.Route);
        ApplyContext(options, request.Context);

        PipelineMetadata.AttachOriginalRequest(options, request);
        return options;
    }

    /// <summary>Copies only when the selected model refuses a caller's typed sampling field.</summary>
    internal static (AiChatRequest Request, string? Note) RestrictSampling(AiModelLimits? limits, AiChatRequest request)
    {
        if (limits is null || request.Options is not { } options) return (request, null);

        var sampling = limits.Sampling;
        var dropTemperature = options.Temperature is not null && (sampling & AiSampling.Temperature) == 0;
        var dropTopP = options.TopP is not null && (sampling & AiSampling.TopP) == 0;
        var dropSeed = options.Seed is not null && (sampling & AiSampling.Seed) == 0;
        var dropStop = options.Stop is { Length: > 0 } && (sampling & AiSampling.Stop) == 0;
        if (!dropTemperature && !dropTopP && !dropSeed && !dropStop) return (request, null);

        var dropped = new List<string>(4);
        if (dropTemperature) dropped.Add("temperature");
        if (dropTopP) dropped.Add("top_p");
        if (dropSeed) dropped.Add("seed");
        if (dropStop) dropped.Add("stop");
        var restricted = options with
        {
            Temperature = dropTemperature ? null : options.Temperature,
            TopP = dropTopP ? null : options.TopP,
            Seed = dropSeed ? null : options.Seed,
            Stop = dropStop ? null : options.Stop
        };
        return (request with { Options = restricted }, $"Dropped sampling fields: {string.Join(", ", dropped)}");
    }

    public static EmbeddingGenerationOptions CreateEmbeddingOptions(AiEmbeddingsRequest request)
    {
        var options = new EmbeddingGenerationOptions
        {
            ModelId = request.Model,
        };

        PipelineMetadata.AttachOriginalRequest(options, request);
        return options;
    }

    public static AiChatRequest CreateChatRequest(IEnumerable<ChatMessage> messages, ChatOptions? options)
    {
        if (PipelineMetadata.TryGetOriginalChatRequest(options) is { } original)
        {
            return original;
        }

        var mapped = new AiChatRequest
        {
            Messages = ChatMessageMapper.ToAiMessages(messages),
            Model = options?.ModelId,
            Options = ExtractPromptOptions(options),
            Tools = ExtractTools(options),
            Route = ExtractRouteHints(options),
            Context = ExtractContext(options),
        };

        return mapped;
    }

    public static AiEmbeddingsRequest CreateEmbeddingRequest(IEnumerable<string> inputs, EmbeddingGenerationOptions? options)
    {
        if (PipelineMetadata.TryGetOriginalEmbeddingRequest(options) is { } original)
        {
            return original;
        }

        return new AiEmbeddingsRequest
        {
            Input = new List<string>(inputs),
            Model = options?.ModelId,
        };
    }

    private static void ApplyPromptOptions(ChatOptions options, AiPromptOptions? prompt)
    {
        if (prompt is null)
        {
            return;
        }

        if (prompt.Temperature is { } temperature)
        {
            options.Temperature = (float)temperature;
        }

        if (prompt.MaxOutputTokens is { } maxTokens)
        {
            options.MaxOutputTokens = maxTokens;
        }

        if (prompt.TopP is { } topP)
        {
            options.TopP = (float)topP;
        }

        if (prompt.Stop is { Length: > 0 })
        {
            options.StopSequences = new List<string>(prompt.Stop);
        }

        if (prompt.Seed is { } seed)
        {
            options.Seed = seed;
        }

        if (!string.IsNullOrWhiteSpace(prompt.ResponseFormat))
        {
            options.ResponseFormat =
                prompt.ResponseFormat.Equals("json", System.StringComparison.OrdinalIgnoreCase) ||
                prompt.ResponseFormat.Equals("json_object", System.StringComparison.OrdinalIgnoreCase)
                    ? ChatResponseFormat.Json
                    : ChatResponseFormat.Text;
        }

        options.AdditionalProperties ??= new AdditionalPropertiesDictionary();

        if (!string.IsNullOrWhiteSpace(prompt.Profile))
        {
            options.AdditionalProperties[ProfileKey] = prompt.Profile;
        }

        if (prompt.Think is { } think)
        {
            options.AdditionalProperties[ThinkKey] = think;
        }

        if (prompt.Effort is { } effort)
        {
            options.AdditionalProperties[EffortKey] = effort;
        }

        if (prompt.ThinkingBudgetTokens is { } thinkingBudgetTokens)
        {
            options.AdditionalProperties[ThinkingBudgetTokensKey] = thinkingBudgetTokens;
        }

        if (prompt.VendorOptions is { Count: > 0 })
        {
            foreach (var pair in prompt.VendorOptions)
            {
                options.AdditionalProperties[pair.Key] = pair.Value;
            }
        }

        if (prompt.ResponseSchema is JsonElement responseSchema)
        {
            options.ResponseFormat ??= ChatResponseFormat.Json;
            options.AdditionalProperties[ResponseSchemaKey] = responseSchema;
        }

        if (!string.IsNullOrWhiteSpace(prompt.ResponseSchemaName))
        {
            options.AdditionalProperties[ResponseSchemaNameKey] = prompt.ResponseSchemaName;
        }
    }

    private static void ApplyRouteHints(ChatOptions options, AiRouteHints? hints)
    {
        if (hints is null)
        {
            return;
        }

        options.AdditionalProperties ??= new AdditionalPropertiesDictionary();

        if (!string.IsNullOrWhiteSpace(hints.Source))
        {
            options.AdditionalProperties[RouteSourceKey] = hints.Source;
        }

        if (!string.IsNullOrWhiteSpace(hints.Policy))
        {
            options.AdditionalProperties[RoutePolicyKey] = hints.Policy;
        }

        if (!string.IsNullOrWhiteSpace(hints.StickyKey))
        {
            options.AdditionalProperties[RouteStickyKey] = hints.StickyKey;
        }
    }

    private static void ApplyContext(ChatOptions options, AiConversationContext? context)
    {
        if (context is null)
        {
            return;
        }

        options.AdditionalProperties ??= new AdditionalPropertiesDictionary();

        if (!string.IsNullOrWhiteSpace(context.Profile))
        {
            options.AdditionalProperties[ProfileKey] = context.Profile;
        }

        if (context.Tags is { Count: > 0 })
        {
            options.AdditionalProperties[ContextTagsKey] = context.Tags;
        }

        if (context.GroundingReferences is { Count: > 0 })
        {
            options.AdditionalProperties[ContextGroundingKey] = context.GroundingReferences;
        }
    }

    private static AiPromptOptions? ExtractPromptOptions(ChatOptions? options)
    {
        if (options is null)
        {
            return null;
        }

        var profile = TryGetAdditional<string>(options, ProfileKey);
        var think = TryGetAdditional<bool?>(options, ThinkKey);
        var effort = TryGetAdditional<AiReasoningEffort?>(options, EffortKey);
        var thinkingBudgetTokens = TryGetAdditional<int?>(options, ThinkingBudgetTokensKey);
        JsonElement? responseSchema = options.AdditionalProperties is not null &&
            options.AdditionalProperties.TryGetValue(ResponseSchemaKey, out var rawSchema) &&
            rawSchema is JsonElement schemaEl
                ? schemaEl.Clone()
                : null;
        var responseSchemaName = TryGetAdditional<string>(options, ResponseSchemaNameKey);

        IDictionary<string, JsonElement>? vendor = null;
        if (options.AdditionalProperties is { Count: > 0 })
        {
            vendor = new Dictionary<string, JsonElement>();
            foreach (var pair in options.AdditionalProperties)
            {
                if (pair.Key is ProfileKey or ThinkKey or EffortKey or ThinkingBudgetTokensKey or RouteSourceKey or LegacyRouteAdapterKey or RoutePolicyKey or RouteStickyKey or ContextTagsKey or ContextGroundingKey or ResponseSchemaKey or ResponseSchemaNameKey)
                {
                    continue;
                }

                if (pair.Value is JsonElement element)
                {
                    vendor[pair.Key] = element.Clone();
                }
                else if (pair.Value is not null)
                {
                    vendor[pair.Key] = JsonSerializer.SerializeToElement(pair.Value, pair.Value.GetType(), KoanJson.WireOptions);
                }
            }

            if (vendor.Count == 0)
            {
                vendor = null;
            }
        }

        return new AiPromptOptions
        {
            Temperature = options.Temperature,
            MaxOutputTokens = options.MaxOutputTokens,
            TopP = options.TopP,
            Stop = options.StopSequences?.Count > 0 ? options.StopSequences.ToArray() : null,
            Seed = options.Seed is long l ? (int?)l : null,
            ResponseFormat = options.ResponseFormat switch
            {
                ChatResponseFormatJson => "json",
                _ => null,
            },
            ResponseSchema = responseSchema,
            ResponseSchemaName = responseSchemaName,
            Profile = profile,
            Think = think,
            Effort = effort,
            ThinkingBudgetTokens = thinkingBudgetTokens,
            VendorOptions = vendor,
        };
    }

    private static AiRouteHints? ExtractRouteHints(ChatOptions? options)
    {
        if (options?.AdditionalProperties is not { Count: > 0 })
        {
            return null;
        }

        return new AiRouteHints
        {
            Source = TryGetAdditional<string>(options, RouteSourceKey)
                ?? TryGetAdditional<string>(options, LegacyRouteAdapterKey),
            Policy = TryGetAdditional<string>(options, RoutePolicyKey),
            StickyKey = TryGetAdditional<string>(options, RouteStickyKey),
        };
    }

    private static AiConversationContext? ExtractContext(ChatOptions? options)
    {
        if (options?.AdditionalProperties is not { Count: > 0 })
        {
            return null;
        }

        return new AiConversationContext
        {
            Profile = TryGetAdditional<string>(options, ProfileKey),
            Tags = TryGetAdditional<IDictionary<string, string>>(options, ContextTagsKey),
            GroundingReferences = TryGetAdditional<IList<string>>(options, ContextGroundingKey),
        };
    }

    private static void ApplyTools(ChatOptions options, IReadOnlyList<AiToolDefinition>? tools)
    {
        if (tools is null || tools.Count == 0)
        {
            return;
        }

        options.Tools ??= new List<AITool>(tools.Count);
        foreach (var tool in tools)
        {
            var schemaJson = string.IsNullOrWhiteSpace(tool.ParametersSchema) ? "{}" : tool.ParametersSchema;
            using var doc = JsonDocument.Parse(schemaJson);
            options.Tools.Add(AIFunctionFactory.CreateDeclaration(tool.Name, tool.Description, doc.RootElement.Clone()));
        }
    }

    private static IReadOnlyList<AiToolDefinition>? ExtractTools(ChatOptions? options)
    {
        if (options?.Tools is not { Count: > 0 })
        {
            return null;
        }

        var extracted = new List<AiToolDefinition>(options.Tools.Count);
        foreach (var tool in options.Tools)
        {
            if (tool is AIFunctionDeclaration declaration)
            {
                var schema = declaration.JsonSchema.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
                    ? null
                    : declaration.JsonSchema.GetRawText();
                extracted.Add(new AiToolDefinition(declaration.Name, declaration.Description, schema));
            }
        }

        return extracted.Count > 0 ? extracted : null;
    }

    private static T? TryGetAdditional<T>(ChatOptions options, string key)
    {
        if (options.AdditionalProperties is null)
        {
            return default;
        }

        return options.AdditionalProperties.TryGetValue(key, out var value) && value is T typed
            ? typed
            : default;
    }
}
