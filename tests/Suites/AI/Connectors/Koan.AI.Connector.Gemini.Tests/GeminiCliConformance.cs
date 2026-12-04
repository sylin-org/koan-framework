using Koan.AI.Connectors.Testing;
using Koan.Testing.Integration;

namespace Koan.AI.Connector.Gemini.Tests;

/// <summary>
/// The CLI form of core's conformance class on the Gemini CLI: the placeholder <c>gemini</c> is the adapter's
/// executable, signed in by <c>~/.gemini/oauth_creds.json</c>. The key the fixture gives is the vendor's configured
/// key, which the adapter passes to the child and the node holds.
/// </summary>
public sealed class GeminiCliConformance() : AiCliConformance("gemini", ".gemini/oauth_creds.json")
{
    /// <inheritdoc />
    protected override string Node => "ai:gemini-cli";

    /// <inheritdoc />
    protected override void Configure(KoanIntegrationHost.Builder host, string executable, int port, string credential)
        => host.WithSetting("Koan:Ai:GeminiCli:Executable", executable)
            .WithSetting("Koan:Ai:Gemini:ApiKey", credential)
            // The cloud source shares the key; it must not reach the vendor either.
            .WithSetting("Koan:Ai:Gemini:BaseUrl", $"http://127.0.0.1:{port}")
            .WithSetting("Koan:Providers:Ai", "gemini-cli")
            // The machine's real agy must not join the topology.
            .WithSetting("Koan:Ai:Agy:Executable", "koan-conformance-no-such-agy");
}

/// <summary>
/// The CLI form of core's conformance class on the Antigravity CLI: the placeholder <c>agy</c> is the adapter's
/// executable, signed in by <c>~/.gemini/antigravity</c>.
/// </summary>
public sealed class AgyCliConformance() : AiCliConformance("agy", ".gemini/antigravity")
{
    /// <inheritdoc />
    protected override string Node => "ai:agy";

    /// <inheritdoc />
    protected override void Configure(KoanIntegrationHost.Builder host, string executable, int port, string credential)
        => host.WithSetting("Koan:Ai:Agy:Executable", executable)
            .WithSetting("Koan:Ai:Gemini:ApiKey", credential)
            .WithSetting("Koan:Ai:Gemini:BaseUrl", $"http://127.0.0.1:{port}")
            .WithSetting("Koan:Providers:Ai", "agy")
            // The machine's real gemini must not join the topology.
            .WithSetting("Koan:Ai:GeminiCli:Executable", "koan-conformance-no-such-gemini");
}
