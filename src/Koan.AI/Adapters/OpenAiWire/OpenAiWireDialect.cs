using Koan.AI.Contracts.Models;
using Koan.Core.Failures;

namespace Koan.AI.Adapters.OpenAiWire;

/// <summary>
/// What one provider on the OpenAI chat-completions wire differs in (Ai§1, Ai§2 sub-layer row): its name, where its
/// routes are, its fixed headers, its error codes and its limits. Data only: the wire
/// (<see cref="OpenAiWireAdapterBase"/>) reads it, and no provider overrides the wire. What a provider serves beyond
/// chat is its adapter type's shape, not a flag here.
/// </summary>
public sealed record OpenAiWireDialect
{
    /// <summary>The provider id: source name, adapter id, and the failure's node (<c>ai:&lt;id&gt;</c>).</summary>
    public required string Id { get; init; }

    /// <summary>The adapter's display name.</summary>
    public required string Name { get; init; }

    /// <summary>The product word in corrective messages (<c>LM Studio</c>, <c>llama.cpp</c>).</summary>
    public required string ProductLabel { get; init; }

    /// <summary>The configuration section of the provider's options (<c>Koan:Ai:LMStudio</c>).</summary>
    public required string Section { get; init; }

    /// <summary>The corrective sentence a failure names: where the server or the key is configured. Never a
    /// credential.</summary>
    public required string SetupHint { get; init; }

    /// <summary>The connection string that places a local server (<c>ConnectionStrings:LMStudio</c>), or null for a
    /// provider placed by its section alone.</summary>
    public string? ConnectionStringName { get; init; }

    /// <summary>The chat-completions route, relative to the base.</summary>
    public string ChatPath { get; init; } = "v1/chat/completions";

    /// <summary>The embeddings route, relative to the base; null when the provider documents none, and its adapter is
    /// then no <c>IEmbed</c>.</summary>
    public string? EmbeddingsPath { get; init; } = "v1/embeddings";

    /// <summary>The model-listing route, relative to the base; null when the provider documents none, and its adapter
    /// is then no <c>IAiModelCatalog</c>: the layer's catalog is its default models, without authority.</summary>
    public string? ModelsPath { get; init; } = "v1/models";

    /// <summary>The route the probe asks (<c>health</c>); null asks <see cref="ModelsPath"/>.</summary>
    public string? ProbePath { get; init; }

    /// <summary>Whether a trailing <c>/v1</c> on a configured base is removed before the <c>v1/...</c> routes are
    /// appended. A provider whose base carries its own version (<c>/api/paas/v4</c>) keeps it.</summary>
    public bool StripVersionSuffix { get; init; } = true;

    /// <summary>The model that answers a request carrying an image when it names only the text default, for a provider
    /// whose text models do not see; null for none.</summary>
    public string? VisionModel { get; init; }

    /// <summary>Whether <c>reasoning_effort</c> is sent for a request's effort.</summary>
    public bool SendsReasoningEffort { get; init; }

    /// <summary>Model name prefixes (after any <c>vendor/</c>) that refuse <c>temperature</c> and <c>top_p</c>: the
    /// wire drops them, and the catalog states the limit on those models' entries.</summary>
    public IReadOnlyList<string> SamplingRestricted { get; init; } = [];

    /// <summary>Fixed headers sent with every request (an account or project header). Never a credential.</summary>
    public IReadOnlyDictionary<string, string> Headers { get; init; } = new Dictionary<string, string>();

    /// <summary>What the provider's error codes mean: the wire's <see cref="Codes"/>, with any of the provider's own.</summary>
    public FailureMap Failures { get; init; } = Codes();

    /// <summary>The limits of a model the provider's catalog does not describe, and the base of every listed entry.</summary>
    public AiModelLimits DefaultLimits { get; init; } = AiModelLimits.Text;

    /// <summary>The vector length of each embedding model the provider documents, by model name (ordinal, ignoring
    /// case): the catalog states it on that model's entry when the server does not.</summary>
    public IReadOnlyDictionary<string, int> Dimensions { get; init; } = new Dictionary<string, int>();

    /// <summary>An endpoint as this provider's route: trimmed, without a trailing <c>/v1</c> when
    /// <see cref="StripVersionSuffix"/>.</summary>
    public string Route(string endpoint)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(endpoint);
        var trimmed = endpoint.Trim().TrimEnd('/');
        return StripVersionSuffix && trimmed.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)
            ? trimmed[..^3].TrimEnd('/')
            : trimmed;
    }

    /// <summary>
    /// The wire's error codes, read from <c>error.code</c> and <c>error.type</c> of a failed body: the account and
    /// rate codes the OpenAI wire family sends, then <paramref name="provider"/>'s own. A code the map does not know
    /// leaves the status to decide.
    /// </summary>
    /// <param name="provider">A provider's own codes (GLM's numeric business codes).</param>
    public static FailureMap Codes(params ReadOnlySpan<(string NativeCode, FailureMeaning Meaning)> provider)
        => new([
            ("invalid_api_key", AdapterFailureKind.Unauthenticated),
            ("insufficient_quota", AdapterFailureKind.Forbidden),
            ("billing_error", AdapterFailureKind.Forbidden),
            // Observed from OpenAI on a 429 for an account whose prepaid balance ran out.
            ("credit_balance_exhausted", AdapterFailureKind.Forbidden),
            ("rate_limit_exceeded", AdapterFailureKind.RateLimited),
            ("server_overloaded", AdapterFailureKind.Overloaded),
            // The AI family reads a conflict as a request the provider will not take as sent.
            ("409", AdapterFailureKind.InvalidRequest),
            .. provider
        ]);

    /// <summary>
    /// The row of a local OpenAI-compatible server, placed by <c>{section}:Endpoints</c> or
    /// <c>ConnectionStrings:{connectionStringName}</c>, with an optional key at <c>{section}:ApiKey</c>.
    /// </summary>
    public static OpenAiWireDialect Local(
        string id, string name, string productLabel, string section, string connectionStringName) => new()
    {
        Id = id,
        Name = name,
        ProductLabel = productLabel,
        Section = section,
        ConnectionStringName = connectionStringName,
        SetupHint = $"Check that {productLabel} is running at the configured endpoint ({section}:Endpoints or " +
                    $"ConnectionStrings:{connectionStringName}), and set {section}:ApiKey when it requires a key."
    };
}
