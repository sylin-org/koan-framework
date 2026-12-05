using System.Net.Sockets;
using AwesomeAssertions;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Core.Routes;
using Koan.Core.Security;
using Koan.Testing.Integration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using Xunit.Sdk;

namespace Koan.Testing.Tests;

/// <summary>
/// POSITIVE proof of the core conformance class: an adapter written for the spec derives it once and passes every
/// inherited spec. Its probe connects and waits for a greeting on the token it is given; its route carries the
/// credential, as a connection string does.
/// </summary>
public sealed class ProofAdapterConformance : AdapterConformance
{
    protected override string Node => ProofAdapter.NodeId;

    protected override void Configure(KoanIntegrationHost.Builder host, int port, string credential)
        => ProofAdapter.Register(host, port, credential, ProofFlaw.None);
}

/// <summary>
/// POSITIVE proof of <see cref="AdapterConformance.ResolveNode"/>: a family whose physical node id carries a
/// route-derived suffix overrides <c>ResolveNode</c> to follow its stable anchor edge and passes all core specs.
/// </summary>
public sealed class AnchoredProofAdapterConformance : AdapterConformance
{
    private const string AnchorId = "proof:default";

    protected override string Node => AnchorId;

    protected override AdapterNode? ResolveNode(AdapterGraph graph)
    {
        if (!graph.TryGetNode(AnchorId, out var anchor)) return null;
        foreach (var dep in anchor.Declaration.Dependencies)
        {
            if (dep.NodeId is { } id && graph.TryGetNode(id, out var target)) return target;
        }
        return anchor;
    }

    protected override void Configure(KoanIntegrationHost.Builder host, int port, string credential)
    {
        ProofAdapter.Register(host, port, credential, ProofFlaw.None);
        host.ConfigureServices(services => services.AddSingleton(new NodeDeclaration(AnchorId, "proof")
        {
            Required = true,
            Dependencies = [NodeDependency.On(ProofAdapter.NodeId)]
        }));
    }
}

/// <summary>
/// TEETH proof: two adapters that each break one rule are driven through the spec that holds it (the fixtures are not
/// public, so xUnit never runs them on their own), and the spec fails.
/// </summary>
public sealed class AdapterConformanceHasTeeth
{
    [Fact]
    public async Task A_probe_that_bounds_its_wait_by_the_wall_clock_fails_the_clock_spec()
    {
        var failure = await Record.ExceptionAsync(() => new WallClockConformance().HostClock());

        failure.Should().BeAssignableTo<IAssertionException>();
        failure!.Message.Should().Contain("bounded its wait by the wall clock");
    }

    [Fact]
    public async Task An_adapter_that_logs_its_credential_fails_secret_redaction()
    {
        var failure = await Record.ExceptionAsync(() => new LeakingConformance().SecretRedaction());

        failure.Should().BeAssignableTo<IAssertionException>();
        failure!.Message.Should().Contain("appeared in: log");
    }

    private sealed class WallClockConformance : AdapterConformance
    {
        protected override string Node => ProofAdapter.NodeId;

        protected override void Configure(KoanIntegrationHost.Builder host, int port, string credential)
            => ProofAdapter.Register(host, port, credential, ProofFlaw.WallClock);
    }

    private sealed class LeakingConformance : AdapterConformance
    {
        protected override string Node => ProofAdapter.NodeId;

        protected override void Configure(KoanIntegrationHost.Builder host, int port, string credential)
            => ProofAdapter.Register(host, port, credential, ProofFlaw.LogsCredential);
    }
}

public enum ProofFlaw
{
    None,
    WallClock,
    LogsCredential
}

/// <summary>
/// An adapter written for the spec: its route is <c>proof://user:key@host:port</c>, its probe connects and waits for
/// one greeting byte, and it declares the credential it expects. A flaw breaks one rule.
/// </summary>
public sealed class ProofAdapter(ProofFlaw flaw, ILogger<ProofAdapter> logger) : IAdapterProbe
{
    public const string NodeId = "proof:store";

    private const string Correction = "Start the proof server at the route's address.";

    public static void Register(KoanIntegrationHost.Builder host, int port, string credential, ProofFlaw flaw)
        => host
            .WithSetting("Proof:Route", $"proof://user:{credential}@127.0.0.1:{port}")
            .WithSetting("Proof:Key", credential)
            .ConfigureServices(services => services.AddSingleton(provider =>
            {
                var configuration = provider.GetRequiredService<IConfiguration>();
                var adapter = new ProofAdapter(flaw, provider.GetRequiredService<ILogger<ProofAdapter>>());
                return new NodeDeclaration(NodeId, "proof")
                {
                    Required = true,
                    Route = configuration["Proof:Route"],
                    Owner = adapter,
                    Profile = new AdapterProfile
                    {
                        Timeout = TimeSpan.FromSeconds(10),
                        Credential = new CredentialResolver().FromOptions("Proof:Key", configuration["Proof:Key"])
                    }
                };
            }));

    public async ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
    {
        if (flaw == ProofFlaw.LogsCredential) logger.LogInformation("Probing {Route}", route);
        using var wall = flaw == ProofFlaw.WallClock ? new CancellationTokenSource(TimeSpan.FromMilliseconds(200)) : null;
        using var linked = wall is null ? null : CancellationTokenSource.CreateLinkedTokenSource(ct, wall.Token);
        var token = linked?.Token ?? ct;
        var address = new Uri(route);
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(address.Host, address.Port, token);
            var greeting = new byte[1];
            var read = await client.GetStream().ReadAsync(greeting, token);
            return read == 1
                ? ProbeResult.Reached($"{route} greeted.")
                : ProbeResult.Failed(AdapterReason.Unreachable, $"{route} closed the connection without a greeting.", Correction);
        }
        catch (Exception error) when (error is SocketException or OperationCanceledException or IOException)
        {
            return ProbeResult.Failed(AdapterReason.Unreachable, $"Nothing answers at {route}: {error.Message}", Correction);
        }
    }
}
