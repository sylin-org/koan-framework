using Koan.AI.Connector.OpenAI.Infrastructure;
using Koan.AI.Connector.OpenAI.Options;
using Koan.AI.Connectors.Testing;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Resilience;
using Koan.Core.Failures;
using Microsoft.Extensions.Logging.Abstractions;

namespace Koan.AI.Connector.OpenAI.Tests.Support;

/// <summary>Provider <c>openai</c>: <c>/v1/...</c>, strict <c>json_schema</c>, <c>OPENAI_API_KEY</c>.</summary>
public sealed class OpenAiWireProfile : WireProfile
{
    public const string Organization = "org-test-not-real";
    public const string Project = "proj_test_not_real";

    public static OpenAiWireProfile Instance { get; } = new();

    public override string ProviderId => "openai";
    public override string ConfigurationSection => "Koan:Ai:OpenAI";
    public override string PathPrefix => "/v1";
    public override string BaseUrlFor(AiWireServer server) => server.BaseUrl;
    public override string? ModelsPath => PathPrefix + "/models";
    public override IReadOnlyList<string> ListedModels =>
        [ChatModel, EmbeddingModel, "gpt-image-1", "gpt-4o-mini-transcribe", "gpt-4o-mini-tts"];
    public override string ChatModel => "gpt-4.1-mini";
    public override string EmbeddingModel => "text-embedding-3-small";
    public override string FakeKey => "sk-test-not-a-real-key-0123456789";
    public override string KeyVariable => "OPENAI_API_KEY";
    public override bool UsesStrictJsonSchema => true;
    public override IReadOnlyDictionary<string, string> AccountHeaders { get; } = new Dictionary<string, string>
    {
        ["OpenAI-Organization"] = Organization,
        ["OpenAI-Project"] = Project
    };
    public override string UnauthorizedCode => "invalid_api_key";

    public override string UnauthorizedBodyEchoing(string key) =>
        $$"""{"error":{"message":"Incorrect API key provided: {{key}}. You can find your API key at https://platform.openai.com/account/api-keys.","type":"invalid_request_error","param":null,"code":"invalid_api_key"} }""";

    public override string RateLimitedBody =>
        """{"error":{"message":"Rate limit reached for requests","type":"requests","param":null,"code":"rate_limit_exceeded"}}""";

    public override string StreamErrorPayload =>
        """{"error":{"message":"The server is overloaded, retry later.","type":"server_error","param":null,"code":"server_overloaded"}}""";

    public override AdapterFailureKind StreamErrorKind => AdapterFailureKind.Overloaded;
    public override string StreamErrorCode => "server_overloaded";

    public override IChatStream CreateAdapter(string baseUrl, AiRetryOptions retry, TimeProvider clock)
    {
        var options = new OpenAiOptions
        {
            ApiKey = FakeKey,
            BaseUrl = baseUrl,
            Organization = Organization,
            Project = Project
        };
        return new OpenAiAdapter(
            OpenAiAdapter.CreateHttp(options, OpenAiWireDialect.OpenAi, retry, clock),
            NullLogger<OpenAiAdapter>.Instance,
            options);
    }
}
