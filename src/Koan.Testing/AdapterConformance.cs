using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Koan.Core;
using Koan.Core.Diagnostics;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Core.Observability.Health;
using Koan.Core.Routes;
using Koan.Core.Security;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Koan.Testing;

/// <summary>
/// The core layer's conformance class (ARCH-0151, core layer 9). An adapter's test project derives it once and
/// supplies one fixture: the node the adapter declares, and how to point the adapter at a loopback port with a
/// credential. Every spec then runs on that adapter through a real <c>AddKoan()</c> host on a controlled
/// <see cref="TimeProvider"/>, and reads the node's <see cref="AdapterNode.Capabilities"/> and
/// <see cref="AdapterNode.Declaration"/> profile to decide what it asserts. A family's class derives this one.
/// </summary>
/// <remarks>
/// Each spec boots its own host. The host clock stands still unless a spec advances it, so an adapter that bounds a
/// wait by the wall clock answers before the host clock has moved, and <see cref="HostClock"/> fails it.
/// </remarks>
public abstract class AdapterConformance
{
    /// <summary>How long a probe is given for an address where nothing listens.</summary>
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(3);

    /// <summary>Maximum time allowed for booting a conformance host against an unreachable loopback port.</summary>
    private static readonly TimeSpan BootTimeout = TimeSpan.FromSeconds(15);

    // Time for an adapter to return once its token is cancelled.
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(2);

    // How long the host clock stands still while a probe waits on an address that never answers.
    private static readonly TimeSpan StandStill = TimeSpan.FromSeconds(1);

    // Far from the wall clock, so an instant read from it never passes for the host's.
    private static readonly DateTimeOffset Epoch = new(2001, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>The id of the node the adapter declares in the host's graph.</summary>
    protected abstract string Node { get; }

    /// <summary>
    /// Resolves the adapter's node from <paramref name="graph"/>. Defaults to looking up <see cref="Node"/>;
    /// a family whose physical source node carries a route-derived id overrides this to follow its stable anchor.
    /// </summary>
    protected virtual AdapterNode? ResolveNode(AdapterGraph graph)
        => graph.TryGetNode(Node, out var node) ? node : null;

    /// <summary>
    /// Points the adapter at <paramref name="port"/> on the loopback address, in its own route form, and gives it
    /// <paramref name="credential"/> where it takes one. An adapter that a package reference brings in needs settings
    /// only; one written in the test project registers itself here too.
    /// </summary>
    protected abstract void Configure(KoanIntegrationHost.Builder host, int port, string credential);

    /// <summary>
    /// Points the adapter at an unreachable route with <paramref name="credential"/> for <see cref="ProbeContract"/>
    /// and <see cref="SecretRedaction"/>. Defaults to <see cref="Configure"/> (network adapters use the closed
    /// loopback <paramref name="port"/>); local-path adapters override this to supply an inaccessible path while
    /// keeping <see cref="Configure"/> on an accessible path for <see cref="HostClock"/>.
    /// </summary>
    protected virtual void ConfigureUnreachable(KoanIntegrationHost.Builder host, int port, string credential)
        => Configure(host, port, credential);

    /// <summary>
    /// <c>ProbeContract</c>: asked about an address where nothing listens, the adapter's probe answers
    /// <see cref="AdapterReason.Unreachable"/> with a correction, within the time it was given, without a throw. An
    /// adapter whose binding has no <see cref="IAdapterProbe"/> has nothing to reach, and passes.
    /// </summary>
    [Fact]
    public async Task ProbeContract()
    {
        await using var host = await Boot(ClosedPort(), unreachable: true);
        var node = host.Node;
        if (node.Capabilities.Get<IAdapterProbe>() is not { } probe) return;

        await ProbeHolds(probe, node.Route!);
    }

    /// <summary>
    /// <c>SecretRedaction</c>: booted with a marker credential and pointed where nothing listens, the node fails, and
    /// the marker appears in no log, fact, health sample, node state or exception. An adapter whose profile declares a
    /// credential source, required or optional, must hold the marker, so that the check is not passed by never receiving
    /// it.
    /// </summary>
    [Fact]
    public async Task SecretRedaction()
    {
        var marker = $"koan-marker-{Guid.CreateVersion7():n}";
        var logs = new CapturedLogs();
        await using var host = await Boot(ClosedPort(), marker, logs, unreachable: true);
        var node = host.Node;
        if (node.Declaration.Profile.Credential.Sources.Count > 0)
        {
            Assert.True(node.Credential == new Secret(marker),
                $"The profile of '{Node}' declares a credential source, but the node does not hold the one the fixture was given " +
                $"(source: {node.CredentialSource ?? "none"}). Configure must hand the adapter the credential it is passed.");
        }

        var thrown = await FirstUse(host);

        var seen = new List<(string Where, string Text)>();
        seen.AddRange(logs.Lines.Select(static line => ("log", line)));
        seen.Add(("facts", KoanFactJson.Serialize(host.Services.GetRequiredService<IKoanRuntimeFacts>().Current)));
        foreach (var sample in host.Services.GetRequiredService<IHealthAggregator>().GetSnapshot().Components)
        {
            seen.Add(("health", $"{sample.Component} {sample.Message} " +
                                string.Join(' ', sample.Facts?.Select(static pair => $"{pair.Key}={pair.Value}") ?? [])));
        }

        foreach (var each in host.Services.GetRequiredService<AdapterGraph>().Nodes)
        {
            seen.Add(("node state", $"{each.Id} {each.Status.Message} {each.Status.Correction}"));
        }

        if (thrown is not null) seen.Add(("exception", thrown.ToString()));

        var leaks = seen.Where(item => item.Text.Contains(marker, StringComparison.Ordinal)).Select(static item => item.Where)
            .Distinct().ToArray();
        Assert.True(leaks.Length == 0,
            $"The credential of '{Node}' appeared in: {string.Join(", ", leaks)}. A credential is a Secret from the point " +
            "it is resolved, revealed only where it is used; pass it, a route that carries it, or a message built from " +
            "either through Redactor before it is written.");
    }

    /// <summary>
    /// The clock: the adapter waits on the host's clock, not the wall clock. Pointed at an address that accepts and
    /// never answers, the probe has not given up while the host clock stands still, and answers
    /// <see cref="AdapterReason.Unreachable"/> once the host clock passes the profile's timeout. A probe that answers
    /// the address as reachable at once did not wait, and passes. Without a probe there is nothing to wait on.
    /// </summary>
    [Fact]
    public async Task HostClock()
    {
        using var silent = new SilentListener();
        await using var host = await Boot(silent.Port);
        var node = host.Node;
        if (node.Capabilities.Get<IAdapterProbe>() is not { } probe) return;

        var timeout = node.Declaration.Profile.Timeout;
        using var deadline = new CancellationTokenSource(timeout, host.Time);
        var running = probe.Probe(node.Route!, deadline.Token).AsTask();
        await Task.WhenAny(running, Task.Delay(StandStill, TestContext.Current.CancellationToken));
        if (running.IsCompletedSuccessfully && running.Result.Reachable) return;

        Assert.False(running.IsCompleted,
            $"{probe.GetType().Name}.Probe gave up on an address that accepts and never answers while the host clock " +
            $"stood still ({Outcome(running)}): it bounded its wait by the wall clock. Take the deadline from the token " +
            "it is given, and any instant from the host's TimeProvider.");

        host.Time.Advance(timeout);
        var finished = await Task.WhenAny(running, Task.Delay(Settle, TestContext.Current.CancellationToken));
        Assert.True(finished == running,
            $"{probe.GetType().Name}.Probe did not return within {Settle.TotalSeconds:0} s of its token being cancelled " +
            "by the host clock.");
        Assert.True(running.IsCompletedSuccessfully,
            $"{probe.GetType().Name}.Probe threw when the host clock passed its timeout ({Outcome(running)}); a probe answers " +
            "with a reason and never throws.");
        Assert.Equal(AdapterReason.Unreachable, running.Result.Reason);
    }

    /// <summary>
    /// The probe contract on a probe that is not yet a node's (a discovery adapter before its family's rebuild,
    /// register R21): asked about <paramref name="unreachableRoute"/>, it answers <see cref="AdapterReason.Unreachable"/>
    /// with a correction, within the time it was given, without a throw. <see cref="ProbeContract"/> runs the same rule.
    /// </summary>
    /// <param name="probe">The probe.</param>
    /// <param name="unreachableRoute">Its own route form, pointing at <see cref="ClosedPort"/> on loopback.</param>
    public static async Task ProbeHolds(IAdapterProbe probe, string unreachableRoute)
    {
        ArgumentNullException.ThrowIfNull(probe);
        using var deadline = new CancellationTokenSource(ProbeTimeout);
        var watch = Stopwatch.StartNew();
        ProbeResult result;
        try
        {
            result = await probe.Probe(unreachableRoute, deadline.Token);
        }
        catch (Exception error)
        {
            Assert.Fail($"{probe.GetType().Name}.Probe threw {error.GetType().Name} for an unreachable route; a probe answers " +
                        $"with a reason and never throws. {error.Message}");
            return;
        }

        watch.Stop();
        Assert.True(watch.Elapsed <= ProbeTimeout + Settle,
            $"{probe.GetType().Name}.Probe took {watch.Elapsed.TotalSeconds:0.0} s for an unreachable route; it was given " +
            $"{ProbeTimeout.TotalSeconds:0} s.");
        Assert.NotNull(result);
        Assert.Equal(AdapterReason.Unreachable, result.Reason);
        Assert.False(string.IsNullOrWhiteSpace(result.Correction), $"{probe.GetType().Name} answered without a correction.");
    }

    /// <summary>A loopback port nothing listens on: bound by the operating system, then released.</summary>
    public static int ClosedPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private async Task<Booted> Boot(int port, string? credential = null, CapturedLogs? logs = null, bool unreachable = false)
    {
        var time = new FakeTimeProvider(Epoch);
        var builder = KoanIntegrationHost.Configure()
            .WithSetting("Koan:Environment", "Test")
            .ConfigureServices(services =>
            {
                services.AddSingleton<TimeProvider>(time);
                if (logs is not null) services.AddLogging(logging => logging.AddProvider(logs));
            });
        var cred = credential ?? $"koan-credential-{Guid.CreateVersion7():n}";
        if (unreachable) ConfigureUnreachable(builder, port, cred);
        else Configure(builder, port, cred);
        builder.ConfigureServices(static services => services.AddKoan());
        var outerCt = TestContext.Current.CancellationToken;
        using var bootCts = CancellationTokenSource.CreateLinkedTokenSource(outerCt);
        bootCts.CancelAfter(BootTimeout);
        IntegrationHost host;
        try
        {
            host = await builder.Start(bootCts.Token);
        }
        catch (OperationCanceledException) when (!outerCt.IsCancellationRequested)
        {
            Assert.Fail($"Host startup for '{Node}' against loopback port {port} timed out after {BootTimeout.TotalSeconds:0} s. " +
                        "An adapter must not block host startup waiting for an unreachable or silent backing store.");
            throw;
        }
        var graph = host.Services.GetRequiredService<AdapterGraph>();
        var node = ResolveNode(graph);
        if (node is null)
        {
            await host.DisposeAsync();
            Assert.Fail($"No node '{Node}' is declared in the host's graph. Configure must bring in the adapter, and Node " +
                        $"must name the node it declares; declared: {string.Join(", ", graph.Nodes.Select(static n => n.Id))}.");
        }

        return new Booted(host, node, time);
    }

    // First use of a node pointed where nothing listens: returns what it threw, or null when it served. The probe
    // answers on its own; if it has not within its time, the host clock passes the node's timeout.
    private static async Task<Exception?> FirstUse(Booted host)
    {
        var ready = host.Node.Ready(TestContext.Current.CancellationToken).AsTask();
        var finished = await Task.WhenAny(ready, Task.Delay(ProbeTimeout + Settle, TestContext.Current.CancellationToken));
        if (finished != ready)
        {
            host.Time.Advance(host.Node.Declaration.Profile.Timeout);
            await Task.WhenAny(ready, Task.Delay(Settle, TestContext.Current.CancellationToken));
        }

        Assert.True(ready.IsCompleted, $"First use of '{host.Node.Id}' did not return after the host clock passed its timeout.");
        return ready.Exception?.InnerException;
    }

    private static string Outcome(Task<ProbeResult> running)
        => running.IsCompletedSuccessfully ? running.Result.ToString()
            : running.Exception?.InnerException is { } error ? $"{error.GetType().Name}: {error.Message}"
            : "cancelled";

    private sealed class Booted(IntegrationHost host, AdapterNode node, FakeTimeProvider time) : IAsyncDisposable
    {
        private readonly IDisposable _scope = host.Enter();

        public IServiceProvider Services => host.Services;

        public AdapterNode Node => node;

        public FakeTimeProvider Time => time;

        public ValueTask DisposeAsync()
        {
            _scope.Dispose();
            return host.DisposeAsync();
        }
    }

    // Every log line the host writes: the formatted message, each structured value, and the exception.
    private sealed class CapturedLogs : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Lines { get; } = new();

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            Lines.Enqueue(state.ToString() ?? string.Empty);
            return null;
        }

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Lines.Enqueue(formatter(state, exception));
            if (state is IEnumerable<KeyValuePair<string, object?>> values)
            {
                foreach (var (_, value) in values) Lines.Enqueue(value?.ToString() ?? string.Empty);
            }

            if (exception is not null) Lines.Enqueue(exception.ToString());
        }

        public void Dispose()
        {
        }
    }

    // An address that accepts a connection and never answers on it.
    private sealed class SilentListener : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly ConcurrentBag<Socket> _held = [];
        private readonly CancellationTokenSource _stop = new();

        public SilentListener()
        {
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Accept();
        }

        public int Port { get; }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
            foreach (var socket in _held) socket.Dispose();
            _stop.Dispose();
        }

        private async Task Accept()
        {
            try
            {
                while (!_stop.IsCancellationRequested) _held.Add(await _listener.AcceptSocketAsync(_stop.Token));
            }
            catch (Exception) when (_stop.IsCancellationRequested)
            {
            }
            catch (SocketException)
            {
            }
        }
    }
}
