using System.Net.Sockets;
using Koan.AI.Cli;
using Koan.AI.Connector.Anthropic.Tests.Support;
using Koan.AI.Testing;
using Koan.Testing;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.AI.Connector.Anthropic.Tests;

/// <summary>
/// Core's conformance class on the Claude CLI. A CLI's route is an executable, not an address, so the fixture maps the
/// loopback port onto the executable: the configured <c>claude</c> resolves to a placeholder file, and the runner that
/// starts it connects to the port first. Where nothing listens, the start fails as a missing process would, and the
/// probe answers Unreachable; where something accepts, the process answers <c>--version</c> at once. The key the
/// fixture gives is the vendor's configured key, which the adapter passes to the child and which signs it in.
/// </summary>
public sealed class ClaudeCliConformance : AdapterConformance, IDisposable
{
    private readonly ClaudeExecutable _claude = new();

    /// <inheritdoc />
    protected override string Node => "ai:anthropic-cli";

    /// <inheritdoc />
    protected override void Configure(KoanIntegrationHost.Builder host, int port, string credential)
        => host.WithSetting("Koan:Ai:AnthropicCli:Executable", _claude.Path)
            .WithSetting("Koan:Ai:Anthropic:ApiKey", credential)
            // The cloud source shares the key; it must not reach the vendor either.
            .WithSetting("Koan:Ai:Anthropic:BaseUrl", $"http://127.0.0.1:{port}")
            .WithSetting("Koan:Providers:Ai", "anthropic-cli")
            .ConfigureServices(services => services.AddSingleton<ICliProcessRunner>(new PortRunner(port)));

    public void Dispose() => _claude.Dispose();

    // The executable "is" the port: a refused connection is a process that cannot start.
    private sealed class PortRunner(int port) : ICliProcessRunner
    {
        private readonly ScriptedCliRunner _answers = new(new CliScript(0, "2.0.0 (Claude Code)"));

        public async Task<CliProcess> Start(CliProcessRequest request, CancellationToken ct = default)
        {
            using (var client = new TcpClient())
            {
                await client.ConnectAsync("127.0.0.1", port, ct);
            }

            return await _answers.Start(request, ct);
        }
    }
}
