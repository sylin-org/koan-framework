using Koan.AI.Connector.OpenAI.Tests.Support;
using Koan.Testing.Integration;

namespace Koan.AI.Connector.OpenAI.Tests;

/// <summary>
/// The AI family's conformance class on the layer's OpenAI wire, through provider <c>glm</c>: routes under
/// <c>/api/paas/v4</c>, no model listing (so no catalog is bound and none is asked), and no native schema (so the typed
/// cells are the layer's instructed fallback, not this adapter's). It inherits core's specs and the family's
/// capability specs.
/// </summary>
public sealed class GlmConformance : OpenAiWireConformance
{
    /// <inheritdoc />
    protected override string Section => "Koan:Ai:Glm";

    /// <inheritdoc />
    protected override string Provider => "glm";

    /// <inheritdoc />
    protected override string Prefix => GlmWireProfile.VersionSegment;

    /// <inheritdoc />
    protected override bool ListsModels => false;

    /// <inheritdoc />
    protected override IReadOnlyList<string> CredentialEnvironment => ["GLM_API_KEY", "ZHIPU_API_KEY"];

    /// <inheritdoc />
    protected override void Configure(KoanIntegrationHost.Builder host, int port, string credential)
        => host.WithSetting($"{Section}:BaseUrl", $"http://127.0.0.1:{port}{Prefix}")
            .WithSetting($"{Section}:ApiKey", credential)
            .WithSetting("Koan:Providers:Ai", Provider)
            // The machine's real codex CLI must not join the topology.
            .WithSetting("Koan:Ai:OpenAiCli:Executable", "koan-conformance-no-such-codex");
}
