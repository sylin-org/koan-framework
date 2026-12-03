using Koan.AI.Connector.OpenAI.Options;
using Koan.AI.Connectors.Testing;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Resilience;
using Koan.Core.Failures;
using Microsoft.Extensions.Logging.Abstractions;

namespace Koan.AI.Connector.OpenAI.Tests.Support;

/// <summary>
/// Provider <c>glm</c>: routes under <c>/api/paas/v4</c> (no <c>/v1</c>), Bearer only, <c>json_object</c> plus a
/// schema instruction, <c>GLM_API_KEY</c>/<c>ZHIPU_API_KEY</c>, numeric business codes in
/// <c>{"error":{"code":"1000","message":...}}</c> (https://docs.z.ai/api-reference/api-code).
/// </summary>
public sealed class GlmWireProfile : WireProfile
{
    public const string VersionSegment = "/api/paas/v4";

    public static GlmWireProfile Instance { get; } = new();

    public override string ProviderId => "glm";
    public override string ConfigurationSection => "Koan:Ai:Glm";
    public override string PathPrefix => VersionSegment;
    public override string BaseUrlFor(AiWireServer server) => server.BaseUrl + VersionSegment;
    public override string ChatModel => "glm-5.1";
    public override string EmbeddingModel => "embedding-3";

    // {32 hex}.{secret}: GLM's key shape, obviously fake.
    public override string FakeKey => "0123456789abcdef0123456789abcdef.notArealGlmSecret";
    public override string KeyVariable => "GLM_API_KEY";
    public override bool UsesStrictJsonSchema => false;
    public override bool SendsAccountHeaders => false;
    public override string UnauthorizedCode => "1000";

    public override string UnauthorizedBodyEchoing(string key) =>
        $$"""{"error":{"code":"1000","message":"Authentication failed for token {{key}}"} }""";

    public override string RateLimitedBody =>
        """{"error":{"code":"1302","message":"Rate limit reached for requests"}}""";

    // 1305: "service temporarily overloaded". The shared classifier knows the GLM business codes, so the same
    // code classifies the same way inside a 200 stream as it does on an error status.
    public override string StreamErrorPayload =>
        """{"error":{"code":"1305","message":"The service may be temporarily overloaded, please try again later"}}""";

    public override AdapterFailureKind StreamErrorKind => AdapterFailureKind.Overloaded;
    public override string StreamErrorCode => "1305";

    public override IChatAdapter CreateAdapter(HttpClient http, string baseUrl, AiRetryOptions retry, TimeProvider clock)
        => new GlmAdapter(
            http,
            NullLogger<GlmAdapter>.Instance,
            new GlmOptions
            {
                ApiKey = FakeKey,
                BaseUrl = baseUrl
            },
            retry,
            clock);
}
