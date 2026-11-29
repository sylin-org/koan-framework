namespace Koan.AI.Connector.OpenAI.Infrastructure;

/// <summary>How a wire dialect carries <c>AiPromptOptions.ResponseSchema</c>.</summary>
internal enum OpenAiStructuredOutputMode
{
    /// <summary><c>response_format: {type: "json_schema", json_schema: {name, strict: true, schema}}</c> (OpenAI).</summary>
    StrictJsonSchema,

    /// <summary><c>response_format: {type: "json_object"}</c> plus the schema as a system instruction (GLM documents
    /// only <c>text</c> and <c>json_object</c>).</summary>
    JsonObjectWithSchemaInstruction
}
