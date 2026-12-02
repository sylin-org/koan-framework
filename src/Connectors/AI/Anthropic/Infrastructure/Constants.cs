namespace Koan.AI.Connector.Anthropic.Infrastructure;

internal static class Constants
{
    public const string Section = "Koan:Ai:Anthropic";

    public static class Configuration
    {
        public const string ConnectionStringName = "Anthropic";
    }

    public static class EnvironmentVariables
    {
        public const string ApiKey = "ANTHROPIC_API_KEY";
    }

    public static class Defaults
    {
        public const string BaseUrl = "https://api.anthropic.com";
        public const string AnthropicVersion = "2023-06-01";
        public const string DefaultModel = "claude-sonnet-4-6";
        public const int DefaultMaxTokens = 4096;
        public const bool EnablePromptCaching = true;
        public const int PromptCacheMinLength = 1024;
        public const int Priority = 51;
        public const int CliPriority = 32;
        public const string Transport = "auto";
        public const bool AllowCliInProduction = false;
        public const string CliExecutable = "claude";
        public const int RequestTimeoutSeconds = 120;
        public const int CliTimeoutSeconds = 180;
    }

    public static class Adapter
    {
        public const string Type = "anthropic";
        public const string DisplayName = "Anthropic Cloud API";
        public const string MessagesPath = "v1/messages";
        public const string ModelsPath = "v1/models";
        public const string SetupHint = "Set Koan:Ai:Anthropic:ApiKey or the ANTHROPIC_API_KEY environment variable to enable the Anthropic Cloud API.";
    }

    /// <summary>
    /// Anthropic native structured outputs: <c>output_config: { format: { type: "json_schema", schema } }</c>, answered
    /// as ordinary text content (https://platform.claude.com/docs/en/build-with-claude/structured-outputs).
    /// </summary>
    public static class StructuredOutput
    {
        public const string OutputConfigField = "output_config";
        public const string FormatField = "format";
        public const string TypeField = "type";
        public const string SchemaField = "schema";
        public const string JsonSchemaFormat = "json_schema";

        public const string TypeKeyword = "type";
        public const string PropertiesKeyword = "properties";
        public const string AdditionalPropertiesKeyword = "additionalProperties";
        public const string ObjectType = "object";

        /// <summary>JSON Pointer (URI fragment form) of the schema root, used to name a rejected location.</summary>
        public const string SchemaRootPointer = "#";

        /// <summary>Format string; <c>{0}</c> is the JSON Pointer of the offending schema. Never carries schema content.</summary>
        public const string OpenObjectMessage =
            "Anthropic structured output requires additionalProperties: false on every object, but the ResponseSchema declares another additionalProperties value at '{0}'. A dictionary-typed member (Dictionary<,>, IDictionary<,>) produces such an open object; model it as a list of key/value records or a class with named properties, or route the request to another provider.";

        /// <summary>Keywords whose value maps names to subschemas.</summary>
        public static readonly string[] SchemaMapKeywords = ["properties", "$defs", "definitions"];

        /// <summary>Keywords whose value is one subschema or an array of subschemas.</summary>
        public static readonly string[] SubschemaKeywords = ["items", "prefixItems", "anyOf", "allOf", "oneOf"];

        public const string RefusalMessage =
            "Anthropic declined the structured-output request (stop_reason 'refusal'). A refusal does not follow the requested JSON Schema, so no result was returned; rephrase the request or route it to another provider.";

        public const string TruncatedMessage =
            "Anthropic stopped the structured-output response at max_tokens before the JSON was complete, so no partial result was returned. Raise the request's MaxOutputTokens (ChatOptions.MaxTokens) or Koan:Ai:Anthropic:DefaultMaxTokens.";

        public const string ContextWindowExceededMessage =
            "Anthropic stopped the structured-output response at model_context_window_exceeded: the response filled the model's context window before the JSON was complete, so no partial result was returned. Shorten the conversation or prompt, or route the request to a model with a larger context window.";
    }

    /// <summary>Messages API <c>stop_reason</c> values the adapter acts on.</summary>
    public static class StopReasons
    {
        public const string Refusal = "refusal";
        public const string MaxTokens = "max_tokens";
        public const string ModelContextWindowExceeded = "model_context_window_exceeded";
    }

    /// <summary>Server-sent-event field prefixes of the Messages streaming wire.</summary>
    public static class Sse
    {
        public const string EventField = "event:";
        public const string DataField = "data:";
    }

    /// <summary>Operation names used in failure log lines.</summary>
    public static class Logging
    {
        public const string MessagesOperation = "messages request";
        public const string StreamOperation = "messages stream";
        public const string ModelsOperation = "model listing";
    }

    public static class Cli
    {
        public const string Type = "anthropic-cli";
        public const string DisplayName = "Anthropic Claude CLI";
        public const string Endpoint = "cli://claude";
        public const string Member = "anthropic-cli::local";
        public const string Origin = "cli";
        public const string Policy = "Fallback";
        public const string DefaultSentinelModel = "default";
        public const string SetupHint = "Install @anthropic-ai/claude-code and run 'claude login'";
    }

    public static class Headers
    {
        public const string ApiKey = "x-api-key";
        public const string AnthropicVersion = "anthropic-version";
    }

    public static class LogActions
    {
        public const string Activation = "anthropic.activation";
        public const string CliActivation = "anthropic.cli.activation";
    }

    /// <summary>Extended thinking (<c>thinking</c>), effort (<c>output_config.effort</c>), and sampling omission constants.</summary>
    public static class Thinking
    {
        public const string ThinkingField = "thinking";
        public const string TypeField = "type";
        public const string EnabledType = "enabled";
        public const string DisabledType = "disabled";
        public const string BudgetTokensField = "budget_tokens";
        public const string EffortField = "effort";
        public const int DefaultBudgetTokens = 1024;
        public const string TemperatureField = "temperature";
        public const string TopPField = "top_p";

        public static readonly string[] SamplingRestrictedModelPrefixes =
        [
            "claude-opus-4-6",
            "claude-sonnet-4-6",
            "claude-haiku-4-6"
        ];
    }
}
