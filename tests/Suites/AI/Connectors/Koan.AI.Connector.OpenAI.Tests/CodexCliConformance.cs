using Koan.AI.Connectors.Testing;
using Koan.Testing.Integration;

namespace Koan.AI.Connector.OpenAI.Tests;

/// <summary>
/// The CLI form of core's conformance class on the Codex CLI: the placeholder <c>codex</c> is the adapter's executable,
/// signed in by <c>~/.codex/auth.json</c>. The key the fixture gives is the vendor's configured key, which the adapter
/// passes to the child and the node holds.
/// </summary>
public sealed class CodexCliConformance() : AiCliConformance("codex", ".codex/auth.json")
{
    /// <inheritdoc />
    protected override string Node => "ai:openai-cli";

    /// <inheritdoc />
    protected override void Configure(KoanIntegrationHost.Builder host, string executable, int port, string credential)
        => host.WithSetting("Koan:Ai:OpenAiCli:Executable", executable)
            .WithSetting("Koan:Ai:OpenAI:ApiKey", credential)
            // The cloud source shares the key; it must not reach the vendor either.
            .WithSetting("Koan:Ai:OpenAI:BaseUrl", $"http://127.0.0.1:{port}")
            .WithSetting("Koan:Providers:Ai", "openai-cli");
}
