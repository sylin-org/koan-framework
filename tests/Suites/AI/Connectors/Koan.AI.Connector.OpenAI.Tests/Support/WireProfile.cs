using Koan.AI.Connectors.Testing;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Resilience;
using Koan.Core.Failures;

namespace Koan.AI.Connector.OpenAI.Tests.Support;

/// <summary>
/// One provider served by this package's OpenAI chat-completions wire. The conformance base runs every cell against
/// each profile, so <c>openai</c> and <c>glm</c> cannot drift; a profile states only what its provider's wire differs
/// in (paths, credential variables, structured-output mechanism, error codes).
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

    /// <summary>The environment variable the corrective message must name.</summary>
    public abstract string KeyVariable { get; }

    /// <summary>Whether a JSON Schema request is sent as strict <c>json_schema</c> (else <c>json_object</c> plus an instruction).</summary>
    public abstract bool UsesStrictJsonSchema { get; }

    /// <summary>Whether <c>OpenAI-Organization</c> / <c>OpenAI-Project</c> are sent.</summary>
    public abstract bool SendsAccountHeaders { get; }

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
    /// AdapterHttp the module builds; the result also implements <see cref="IEmbed"/>.</summary>
    public abstract IChatStream CreateAdapter(string baseUrl, AiRetryOptions retry, TimeProvider clock);

    /// <summary>Builds the adapter pointed at <paramref name="server"/>.</summary>
    public IChatStream CreateAdapter(AiWireServer server, AiRetryOptions retry, TimeProvider clock)
        => CreateAdapter(BaseUrlFor(server), retry, clock);

    /// <summary>The configuration a real AddKoan() host needs to activate only this provider against <paramref name="server"/>.</summary>
    public Dictionary<string, string?> HostSettings(AiWireServer server) => new(StringComparer.OrdinalIgnoreCase)
    {
        [$"{ConfigurationSection}:ApiKey"] = FakeKey,
        [$"{ConfigurationSection}:BaseUrl"] = BaseUrlFor(server),
        // The switchboard names this provider's source, so no local CLI answers in a hermetic host.
        ["Koan:Providers:Ai"] = ProviderId
    };

    /// <inheritdoc />
    public override string ToString() => ProviderId;
}
