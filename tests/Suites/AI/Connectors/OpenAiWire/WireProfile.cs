using Koan.AI.Contracts.Adapters;
using Koan.AI.Resilience;
using Koan.Core.Failures;

namespace Koan.AI.Connectors.Testing.OpenAiWire;

/// <summary>
/// One provider served over the OpenAI chat-completions wire. The shared wire specs run every cell against each
/// profile, so the providers cannot drift; a profile states only what its provider differs in (paths, where its key
/// is named, structured-output mechanism, error codes, account headers).
/// </summary>
public abstract class WireProfile
{
    /// <summary>The provider id: source name, adapter id, and <see cref="AdapterFailureException.NodeId"/>.</summary>
    public abstract string ProviderId { get; }

    /// <summary>The options section, for example <c>Koan:Ai:OpenAI</c>.</summary>
    public abstract string ConfigurationSection { get; }

    /// <summary>The version prefix the provider's routes live under on the wire server.</summary>
    public abstract string PathPrefix { get; }

    /// <summary>The configured base URL for a wire server (the server root, or root plus a version segment).</summary>
    public abstract string BaseUrlFor(AiWireServer server);

    /// <summary>The chat-completions route as it must cross the wire.</summary>
    public string ChatPath => PathPrefix + "/chat/completions";

    /// <summary>The model-listing route the host's startup validation reads, or null when the provider documents none.</summary>
    public virtual string? ModelsPath => null;

    /// <summary>The route the node's probe asks, when it is not <see cref="ModelsPath"/>; the host answers it 200.</summary>
    public virtual string? ProbePath => null;

    /// <summary>The model ids the provider's listing answers with: every default model its source names.</summary>
    public virtual IReadOnlyList<string> ListedModels => [ChatModel, EmbeddingModel];

    /// <summary>The embeddings route as it must cross the wire.</summary>
    public string EmbeddingsPath => PathPrefix + "/embeddings";

    /// <summary>The provider's default chat model.</summary>
    public abstract string ChatModel { get; }

    /// <summary>The provider's default embedding model.</summary>
    public abstract string EmbeddingModel { get; }

    /// <summary>An obviously fake key in the provider's key shape.</summary>
    public abstract string FakeKey { get; }

    /// <summary>Where the key is configured, as the corrective message must name it (a variable or a setting).</summary>
    public abstract string KeyVariable { get; }

    /// <summary>Whether a JSON Schema request is sent as strict <c>json_schema</c> (else <c>json_object</c> plus an instruction).</summary>
    public abstract bool UsesStrictJsonSchema { get; }

    /// <summary>The fixed account headers every request carries; none for a provider that sends none.</summary>
    public virtual IReadOnlyDictionary<string, string> AccountHeaders { get; } = new Dictionary<string, string>();

    /// <summary>A 401 body in the provider's error shape that echoes the rejected key.</summary>
    public abstract string UnauthorizedBodyEchoing(string key);

    /// <summary>The vendor code the 401 body carries.</summary>
    public abstract string UnauthorizedCode { get; }

    /// <summary>A 429 body in the provider's error shape.</summary>
    public abstract string RateLimitedBody { get; }

    /// <summary>An error payload the provider sends inside a 200 stream.</summary>
    public abstract string StreamErrorPayload { get; }

    /// <summary>The kind the shared classifier assigns <see cref="StreamErrorPayload"/>.</summary>
    public abstract AdapterFailureKind StreamErrorKind { get; }

    /// <summary>The vendor code <see cref="StreamErrorPayload"/> carries.</summary>
    public abstract string StreamErrorCode { get; }

    /// <summary>Builds the provider's adapter at <paramref name="baseUrl"/> with the fake key, on the production
    /// AdapterHttp the module builds; the result also implements <see cref="IEmbed"/>. Null for a provider whose adapter
    /// is taken from its node in a started host, with the client compose bound.</summary>
    public virtual IChatStream? CreateAdapter(string baseUrl, AiRetryOptions retry, TimeProvider clock) => null;

    /// <summary>Builds the adapter pointed at <paramref name="server"/>, or null (see the overload).</summary>
    public IChatStream? CreateAdapter(AiWireServer server, AiRetryOptions retry, TimeProvider clock)
        => CreateAdapter(BaseUrlFor(server), retry, clock);

    /// <summary>The configuration a real AddKoan() host needs to activate only this provider against <paramref name="server"/>.</summary>
    public virtual Dictionary<string, string?> HostSettings(AiWireServer server) => new(StringComparer.OrdinalIgnoreCase)
    {
        [$"{ConfigurationSection}:ApiKey"] = FakeKey,
        [$"{ConfigurationSection}:BaseUrl"] = BaseUrlFor(server),
        // The switchboard names this provider's source, so no local CLI answers in a hermetic host.
        ["Koan:Providers:Ai"] = ProviderId
    };

    /// <inheritdoc />
    public override string ToString() => ProviderId;
}

/// <summary>
/// A local OpenAI-compatible server (LM Studio, llama.cpp) on the layer's wire: placed by <c>{section}:Endpoints</c>,
/// its optional key at <c>{section}:ApiKey</c>, routes under <c>/v1</c>, strict <c>json_schema</c>, the OpenAI error
/// shape. Its adapter is the node's, so every cell runs on the client compose bound.
/// </summary>
public abstract class LocalWireProfile : WireProfile
{
    public override string PathPrefix => "/v1";
    public override string BaseUrlFor(AiWireServer server) => server.BaseUrl;
    public override string? ModelsPath => PathPrefix + "/models";
    public override string ChatModel => "local-chat-model";
    public override string EmbeddingModel => "local-embedding-model";
    public override string FakeKey => "local-test-key-not-real-0123456789";
    public override string KeyVariable => $"{ConfigurationSection}:ApiKey";
    public override bool UsesStrictJsonSchema => true;
    public override string UnauthorizedCode => "invalid_api_key";

    public override string UnauthorizedBodyEchoing(string key) =>
        $$"""{"error":{"message":"Incorrect API key provided: {{key}}.","type":"invalid_request_error","param":null,"code":"invalid_api_key"} }""";

    public override string RateLimitedBody =>
        """{"error":{"message":"Rate limit reached for requests","type":"requests","param":null,"code":"rate_limit_exceeded"}}""";

    public override string StreamErrorPayload =>
        """{"error":{"message":"The server is overloaded, retry later.","type":"server_error","param":null,"code":"server_overloaded"}}""";

    public override AdapterFailureKind StreamErrorKind => AdapterFailureKind.Overloaded;
    public override string StreamErrorCode => "server_overloaded";

    public override Dictionary<string, string?> HostSettings(AiWireServer server) => new(StringComparer.OrdinalIgnoreCase)
    {
        [$"{ConfigurationSection}:Endpoints:0"] = BaseUrlFor(server),
        [$"{ConfigurationSection}:ApiKey"] = FakeKey,
        [$"{ConfigurationSection}:DefaultModel"] = ChatModel,
        ["Koan:Providers:Ai"] = ProviderId
    };
}
