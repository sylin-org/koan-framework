using AwesomeAssertions;
using Koan.AI.Cli;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Testing;
using Xunit;

namespace Koan.Tests.AI.Unit.Specs.Cli;

/// <summary>
/// A CLI process starts without a shell and inside a private sandbox: a Windows batch shim that does not name a node
/// script is refused rather than run through cmd.exe, the sandbox directory is owner-only, and the image a CLI wrote is
/// never a link the agent planted.
/// </summary>
public sealed class CliProcessLaunchSpec : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "koan-cli-launch-spec-" + Guid.NewGuid().ToString("N"));

    public CliProcessLaunchSpec() => Directory.CreateDirectory(_directory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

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
    public async Task A_batch_shim_that_names_no_node_script_is_refused_and_reads_as_a_failed_probe()
    {
        if (!OperatingSystem.IsWindows()) return;

        var shim = Path.Combine(_directory, "stub-shim.cmd");
        File.WriteAllText(shim, "@echo off\r\nstub-native.exe %*\r\n");

        var refused = () => CliExecutableResolver.Resolve(shim, null, _directory);
        refused.Should().Throw<InvalidOperationException>().WithMessage("*cmd.exe*");

        var cli = new LaunchCli(shim, new ScriptedCliRunner(new CliScript(0, "1.0.0 (stub)")));
        var probe = await cli.Probe(shim, Ct);
        probe.Reachable.Should().BeFalse();
    }

    [Fact]
    public void The_sandbox_directory_is_owner_only_where_the_os_has_file_modes()
    {
        if (OperatingSystem.IsWindows()) return;

        using var sandbox = new CliAttachmentSandbox();

        File.GetUnixFileMode(sandbox.SandboxDirectory)
            .Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    [Fact]
    public void The_image_pickup_skips_a_link_the_agent_planted_and_takes_the_regular_file()
    {
        var outside = Path.Combine(_directory, "outside.png");
        File.WriteAllBytes(outside, [1, 2, 3]);
        var sandbox = Path.Combine(_directory, "sandbox");
        Directory.CreateDirectory(sandbox);
        var real = Path.Combine(sandbox, "real.png");
        File.WriteAllBytes(real, [4, 5, 6]);
        File.SetLastWriteTimeUtc(real, DateTime.UtcNow.AddMinutes(-5));

        try
        {
            File.CreateSymbolicLink(Path.Combine(sandbox, "planted.png"), outside);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return;
        }

        LaunchCli.Newest(sandbox).Should().Be(real);
    }

    private sealed class LaunchCli(string executable, ICliProcessRunner? runner = null)
        : CliAdapterBase(runner ?? new ScriptedCliRunner(new CliScript(0, "1.0.0 (stub)")), _homeOf())
    {
        private static string _homeOf() => Path.GetTempPath();

        public override string Id => "launch-cli";
        public override string Name => "Launch CLI";
        public override AiProfile Ai { get; } = new() { Transport = AiTransport.Subscription, Priority = 1, Routes = [executable] };
        protected override CliProfile Cli { get; } = new();

        public static string? Newest(string directory) => NewestImage(directory);

        protected override Task<AiChatResponse> ExecuteCli(AiChatRequest request, CliAttachmentSandbox sandbox, CancellationToken ct)
            => throw new NotSupportedException();
    }
}
