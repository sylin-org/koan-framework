using Koan.AI.Cli;
using Koan.AI.Connector.Anthropic.Tests.Support;
using Koan.AI.Testing;
using Koan.Core;
using Koan.Core.Diagnostics;
using Koan.Core.Hosting.App;
using Koan.Testing;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Koan.AI.Connector.Anthropic.Tests;

/// <summary>
/// Ai§7 on the Anthropic connector's two sources, <c>anthropic</c> (the Messages API) and <c>anthropic-cli</c> (the
/// Claude CLI), on the one <c>Koan:Providers:Ai</c> switchboard: configuration names either; with nothing configured a
/// usable, signed-in CLI goes first even when the API key is present. The CLI is a placeholder executable answered by
/// a scripted runner, so no real claude runs.
/// </summary>
public sealed class ClaudeCliElectionSpec : IDisposable
{
    private const string Key = "sk-ant-election-spec-key";

    private readonly ClaudeExecutable _claude = new();
    private readonly EnvironmentVariableScope _environment = new("ANTHROPIC_API_KEY", null);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _environment.Dispose();
        _claude.Dispose();
    }

    [Fact]
    public async Task With_nothing_configured_a_signed_in_cli_wins_over_a_present_key()
    {
        await using var host = await Start(null, Answer);

        var chat = Elected(host);
        chat.Summary.Should().Contain("'anthropic-cli'");
        chat.ReasonCode.Should().Be("signed-in-cli");
    }

    [Theory]
    [InlineData("anthropic")]
    [InlineData("anthropic-cli")]
    public async Task Configuration_names_either_source(string source)
    {
        await using var host = await Start(source, Answer);

        var chat = Elected(host);
        chat.Summary.Should().Contain($"'{source}'");
        chat.ReasonCode.Should().Be("configured");
    }

    [Fact]
    public async Task A_cli_that_does_not_answer_its_version_is_not_usable_and_the_key_wins()
    {
        await using var host = await Start(null, static _ => new CliScript(127, "", "claude: command failed"));

        Elected(host).Summary.Should().Contain("'anthropic'").And.NotContain("'anthropic-cli'");
    }

    /// <summary>A CLI failure through the layer: the key the child echoes on stderr reaches no log line.</summary>
    [Fact]
    public async Task A_failing_cli_run_writes_no_secret_to_any_log()
    {
        var logs = new CapturingLoggerProvider();
        await using var host = await Start(
            "anthropic-cli",
            request => request.Arguments.Contains("--version")
                ? new CliScript(0, "2.0.0 (Claude Code)")
                : new CliScript(1, "", $"fatal: key {Key} rejected\n" + new string('x', 20_000)),
            logs);

        using (AppHost.PushScope(host.Services))
        {
            var act = () => Ai.Chat("Say hello.", Ct);
            (await act.Should().ThrowAsync<Exception>()).Which.ToString().Should().NotContain(Key);
        }

        logs.Lines.Should().NotContain(line => line.Contains(Key, StringComparison.Ordinal));
    }

    private static CliScript Answer(CliProcessRequest request)
        => request.Arguments.Contains("--version")
            ? new CliScript(0, "2.0.0 (Claude Code)")
            : new CliScript(0, """{"type":"result","subtype":"success","is_error":false,"result":"ok","usage":{"input_tokens":1,"output_tokens":1}}""");

    private async Task<IntegrationHost> Start(string? configured, Func<CliProcessRequest, CliScript> script, CapturingLoggerProvider? logs = null)
    {
        var builder = KoanIntegrationHost.Configure()
            .WithSetting("Koan:Environment", "Test")
            .WithSetting("Koan:Ai:AnthropicCli:Executable", _claude.Path)
            .WithSetting("Koan:Ai:Anthropic:ApiKey", Key)
            // The cloud source must not reach the vendor.
            .WithSetting("Koan:Ai:Anthropic:BaseUrl", $"http://127.0.0.1:{AdapterConformance.ClosedPort()}")
            .ConfigureServices(services =>
            {
                services.AddSingleton<ICliProcessRunner>(new ScriptedCliRunner(script));
                if (logs is not null) services.AddLogging(logging => logging.AddProvider(logs));
            });
        if (configured is not null) builder.WithSetting("Koan:Providers:Ai", configured);
        builder.ConfigureServices(static services => services.AddKoan());
        return await builder.Start(Ct);
    }

    private static KoanFact Elected(IntegrationHost host)
        => host.Services.GetRequiredService<IKoanRuntimeFacts>().Current.Facts
            .Should().ContainSingle(fact => fact.Code == "ai.elected.chat" && fact.Kind == KoanFactKind.Election).Subject;
}
