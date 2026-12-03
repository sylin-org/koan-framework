using Koan.AI.Catalog;
using Koan.AI.Cli;
using Koan.AI.Connector.Anthropic.Tests.Support;
using Koan.AI.Testing;
using Koan.Core;
using Koan.Core.Diagnostics;
using Koan.Core.Hosting.App;
using Koan.Core.Nodes;
using Koan.Testing;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Koan.AI.Connector.Anthropic.Tests;

/// <summary>
/// Ai§7 on the Anthropic connector's two sources, <c>anthropic</c> (the Messages API) and <c>anthropic-cli</c> (the
/// Claude CLI), on the one <c>Koan:Providers:Ai</c> switchboard: configuration names either; with nothing configured a
/// CLI that is signed in by its own sign-in files goes first even when the API key is present, and the key never signs
/// the CLI in. Compose decides from static facts and starts no process; the CLI's probe runs at reach. The CLI is a
/// placeholder executable answered by a scripted runner, and the user's home is a temporary directory, so no real
/// claude runs and no real sign-in counts.
/// </summary>
public sealed class ClaudeCliElectionSpec : IDisposable
{
    private const string Key = "sk-ant-election-spec-key";

    private readonly ClaudeExecutable _claude = new();
    private readonly string _home = Path.Combine(Path.GetTempPath(), "koan-claude-home-" + Guid.NewGuid().ToString("N"));
    private readonly EnvironmentVariableScope _environment = new("ANTHROPIC_API_KEY", null);
    private readonly EnvironmentVariableScope _homeScope;

    public ClaudeCliElectionSpec()
    {
        Directory.CreateDirectory(_home);
        _homeScope = new EnvironmentVariableScope(OperatingSystem.IsWindows() ? "USERPROFILE" : "HOME", _home);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _homeScope.Dispose();
        _environment.Dispose();
        _claude.Dispose();
        try
        {
            Directory.Delete(_home, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task With_nothing_configured_a_signed_in_cli_wins_over_a_present_key()
    {
        SignIn();
        await using var host = await Start(null, Answer);

        var chat = Elected(host);
        chat.Summary.Should().Contain("'anthropic-cli'");
        chat.ReasonCode.Should().Be("signed-in-cli");
    }

    [Fact]
    public async Task A_key_never_signs_the_cli_in_so_with_no_sign_in_file_the_keyed_source_wins_and_says_why()
    {
        var runner = new ScriptedCliRunner(Answer);
        await using var host = await Start(null, runner);

        var chat = Elected(host);
        chat.Summary.Should().Contain("'anthropic'").And.Contain("anthropic-cli: ").And.Contain("is installed but not signed in");
        chat.ReasonCode.Should().Be("priority");
        runner.Requests.Should().BeEmpty("compose reads the machine and starts no process");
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
    public async Task Compose_starts_no_process_and_the_probe_runs_at_reach()
    {
        SignIn();
        AdapterGraph? graph = null;
        var declaredAtStart = new List<bool>();
        var runner = new ScriptedCliRunner(request =>
        {
            // Compose decides before it declares the source's node; the probe runs on the declared node.
            lock (declaredAtStart) declaredAtStart.Add(graph!.TryGetNode(AiSourceSlot.NodeId("anthropic-cli"), out _));
            return Answer(request);
        });
        await using var host = Build(null, runner);
        graph = host.Services.GetRequiredService<AdapterGraph>();
        await host.Start(Ct);

        await AiSourceSlot.Of(graph, "anthropic-cli")!.Node.Ready(Ct);

        runner.Requests.Should().ContainSingle().Which.Arguments.Should().Contain("--version");
        declaredAtStart.Should().Equal(true);
        Elected(host).ReasonCode.Should().Be("signed-in-cli");
    }

    [Fact]
    public async Task A_signed_in_cli_that_does_not_answer_its_version_is_elected_and_its_node_says_why_at_reach()
    {
        SignIn();
        await using var host = await Start(null, static _ => new CliScript(127, "", "claude: command failed"));

        Elected(host).Summary.Should().Contain("'anthropic-cli'");
        var node = AiSourceSlot.Of(host.Services.GetRequiredService<AdapterGraph>(), "anthropic-cli")!.Node;
        var ready = () => node.Ready(Ct).AsTask();
        await ready.Should().ThrowAsync<Exception>();
        node.Status.State.Should().Be(NodeState.Unavailable);
        node.Status.Message.Should().Contain("did not answer --version");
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

    // Claude's own sign-in file, in the temporary home.
    private void SignIn() => File.WriteAllText(Path.Combine(_home, ".claude.json"), "{}");

    private static CliScript Answer(CliProcessRequest request)
        => request.Arguments.Contains("--version")
            ? new CliScript(0, "2.0.0 (Claude Code)")
            : new CliScript(0, """{"type":"result","subtype":"success","is_error":false,"result":"ok","usage":{"input_tokens":1,"output_tokens":1}}""");

    private Task<IntegrationHost> Start(string? configured, Func<CliProcessRequest, CliScript> script, CapturingLoggerProvider? logs = null)
        => Start(configured, new ScriptedCliRunner(script), logs);

    private async Task<IntegrationHost> Start(string? configured, ScriptedCliRunner runner, CapturingLoggerProvider? logs = null)
    {
        var host = Build(configured, runner, logs);
        await host.Start(Ct);
        return host;
    }

    private IntegrationHost Build(string? configured, ScriptedCliRunner runner, CapturingLoggerProvider? logs = null)
    {
        var builder = KoanIntegrationHost.Configure()
            .WithSetting("Koan:Environment", "Test")
            .WithSetting("Koan:Ai:AnthropicCli:Executable", _claude.Path)
            .WithSetting("Koan:Ai:Anthropic:ApiKey", Key)
            // The cloud source must not reach the vendor.
            .WithSetting("Koan:Ai:Anthropic:BaseUrl", $"http://127.0.0.1:{AdapterConformance.ClosedPort()}")
            .ConfigureServices(services =>
            {
                services.AddSingleton<ICliProcessRunner>(runner);
                if (logs is not null) services.AddLogging(logging => logging.AddProvider(logs));
            });
        if (configured is not null) builder.WithSetting("Koan:Providers:Ai", configured);
        builder.ConfigureServices(static services => services.AddKoan());
        return builder.Build();
    }

    private static KoanFact Elected(IntegrationHost host)
        => host.Services.GetRequiredService<IKoanRuntimeFacts>().Current.Facts
            .Should().ContainSingle(fact => fact.Code == "ai.elected.chat" && fact.Kind == KoanFactKind.Election).Subject;
}
