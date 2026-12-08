using Koan.AI;
using Koan.AI.Catalog;
using Koan.AI.Cli;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Testing;
using Koan.Core.Diagnostics;
using Koan.Core.Nodes;
using Koan.Testing.Integration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.AI.Unit.Specs.Cli;

/// <summary>
/// The CLI home belongs to the host that composed it (<see cref="AiCliOptions"/>, <c>Koan:Ai:Cli:Home</c>): a CLI's
/// <c>~/</c> sign-in files are read under its host's home, so two hosts in one process, side by side, each see only
/// their own sign-in. When nothing names a home, the host's home variable setting is used, then the process's profile
/// folder; the process environment is never written or read for it.
/// </summary>
[Trait("Category", "Unit")]
public sealed class AiCliHomeSpec : IDisposable
{
    private const string SignInFile = ".stub-cli/auth.json";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "koan-cli-home-spec-" + Guid.NewGuid().ToString("N"));

    public AiCliHomeSpec()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllBytes(Executable, "not-a-real-cli"u8.ToArray());
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Executable => Path.Combine(_directory, OperatingSystem.IsWindows() ? "stub-cli.exe" : "stub-cli");

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task Two_hosts_side_by_side_each_read_the_cli_sign_in_under_their_own_home()
    {
        var signedIn = Home("signed-in", signIn: true);
        var signedOut = Home("signed-out", signIn: false);

        await using var a = await Start(signedIn);
        await using var b = await Start(signedOut);

        AiCliOptions.Resolve(a.Services).Should().Be(signedIn);
        AiCliOptions.Resolve(b.Services).Should().Be(signedOut);

        var electedInA = Elected(a);
        electedInA.Summary.Should().Contain("'stub-cli'");
        electedInA.ReasonCode.Should().Be("signed-in-cli");

        var electedInB = Elected(b);
        electedInB.Summary.Should().Contain("'stub-cloud'").And.Contain("is installed but not signed in");
        electedInB.ReasonCode.Should().Be("priority");
    }

    [Fact]
    public void The_home_setting_wins_then_the_home_variable_setting_then_the_process_profile_folder()
    {
        var named = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [AiCliOptions.HomeKey] = "/homes/named",
            [AiCliOptions.HomeVariable] = "/homes/variable"
        }).Build();
        var variable = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [AiCliOptions.HomeVariable] = "/homes/variable"
        }).Build();

        AiCliOptions.HomeFrom(named).Should().Be("/homes/named");
        AiCliOptions.HomeFrom(variable).Should().Be("/homes/variable");
        AiCliOptions.HomeFrom(new ConfigurationBuilder().Build()).Should().Be(AiCliOptions.ProcessHome);
        AiCliOptions.HomeKey.Should().Be("Koan:Ai:Cli:Home");
    }

    [Fact]
    public void The_bound_home_is_the_hosts_and_a_provider_without_options_reads_its_configuration()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [AiCliOptions.HomeKey] = "/homes/bound"
        }).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddAi();
        using var bound = services.BuildServiceProvider();

        using var unbound = new ServiceCollection().AddSingleton<IConfiguration>(configuration).BuildServiceProvider();

        AiCliOptions.Resolve(bound).Should().Be("/homes/bound");
        AiCliOptions.Resolve(unbound).Should().Be("/homes/bound");
    }

    [Fact]
    public async Task A_cli_started_for_a_home_that_is_not_the_processes_is_given_it_as_its_home()
    {
        var home = Home("child", signIn: true);
        var runner = new ScriptedCliRunner(new CliScript(0, "1.0.0 (stub)"));
        var cli = new HomeCli(Executable, home, runner);

        var probe = await cli.Probe(Executable, Ct);

        probe.Reachable.Should().BeTrue(probe.Message);
        var started = runner.Requests.Should().ContainSingle().Subject;
        started.EnvironmentVariables.Should().ContainKey("HOME").WhoseValue.Should().Be(home);
        if (OperatingSystem.IsWindows())
            started.EnvironmentVariables.Should().ContainKey("USERPROFILE").WhoseValue.Should().Be(home);
    }

    [Fact]
    public async Task A_cli_on_the_processes_own_home_passes_no_home_to_its_child()
    {
        var runner = new ScriptedCliRunner(new CliScript(0, "1.0.0 (stub)"));
        var cli = new HomeCli(Executable, AiCliOptions.ProcessHome, runner);

        await cli.Probe(Executable, Ct);

        runner.Requests.Should().ContainSingle().Which.EnvironmentVariables.Should().BeNull();
    }

    private string Home(string name, bool signIn)
    {
        var home = Path.Combine(_directory, name);
        Directory.CreateDirectory(home);
        if (signIn)
        {
            var file = Path.Combine(home, SignInFile);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "{}");
        }

        return home;
    }

    private Task<KoanTestHost> Start(string home)
        => KoanTestHost.Start(
            services =>
            {
                services.AddAiProvider(sp => new HomeCli(Executable, AiCliOptions.Resolve(sp)));
                services.AddAiProvider(_ => new StubCloud());
            },
            host =>
            {
                // The vendor CLIs this project references must not be found, whatever this machine has installed.
                foreach (var key in new[] { "Koan:Ai:AnthropicCli:Executable", "Koan:Ai:OpenAiCli:Executable", "Koan:Ai:GeminiCli:Executable", "Koan:Ai:Agy:Executable" })
                    host.WithSetting(key, "koan-spec-missing-cli");
                host.WithSetting(AiCliOptions.HomeKey, home);
            },
            ct: Ct);

    private static KoanFact Elected(KoanTestHost host)
        => host.GetRequiredService<IKoanRuntimeFacts>().Current.Facts
            .Should().ContainSingle(fact => fact.Code == "ai.elected.chat" && fact.Kind == KoanFactKind.Election).Subject;

    /// <summary>A CLI signed in by a file under its home; its version answers from a scripted runner.</summary>
    private sealed class HomeCli(string executable, string home, ICliProcessRunner? runner = null)
        : CliAdapterBase(runner ?? new ScriptedCliRunner(new CliScript(0, "1.0.0 (stub)")), home)
    {
        public override string Id => "stub-cli";
        public override string Name => "Stub CLI";
        public override AiProfile Ai { get; } = new() { Transport = AiTransport.Subscription, Priority = 1, Routes = [executable] };
        protected override CliProfile Cli { get; } = new() { AuthFiles = ["~/" + SignInFile] };

        protected override Task<AiChatResponse> ExecuteCli(AiChatRequest request, CliAttachmentSandbox sandbox, CancellationToken ct)
            => throw new NotSupportedException();
    }

    private sealed class StubCloud : IChat
    {
        public string Id => "stub-cloud";
        public string Name => "Stub Cloud";
        public string Type => "stub";
        public AiProfile Ai { get; } = new() { Transport = AiTransport.Cloud, Priority = 100 };

        public Task<AiChatResponse> Chat(AiChatRequest request, CancellationToken ct = default)
            => throw new NotSupportedException();
    }
}
