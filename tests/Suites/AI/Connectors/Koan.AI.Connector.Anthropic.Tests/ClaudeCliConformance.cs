using Koan.AI.Connectors.Testing;
using Koan.Testing.Integration;

namespace Koan.AI.Connector.Anthropic.Tests;

/// <summary>
/// The CLI form of core's conformance class on the Claude CLI: the placeholder <c>claude</c> is the adapter's
/// executable, signed in by <c>~/.claude.json</c>. The key the fixture gives is the vendor's configured key, which the
/// adapter passes to the child and the node holds.
/// </summary>
public sealed class ClaudeCliConformance() : AiCliConformance("claude", ".claude.json")
{
    /// <inheritdoc />
    protected override string Node => "ai:anthropic-cli";

    /// <inheritdoc />
    protected override void Configure(KoanIntegrationHost.Builder host, string executable, int port, string credential)
        => host.WithSetting("Koan:Ai:AnthropicCli:Executable", executable)
            .WithSetting("Koan:Ai:Anthropic:ApiKey", credential)
            // The cloud source shares the key; it must not reach the vendor either.
            .WithSetting("Koan:Ai:Anthropic:BaseUrl", $"http://127.0.0.1:{port}")
            .WithSetting("Koan:Providers:Ai", "anthropic-cli");
}
