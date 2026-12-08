using Koan.AI.Connectors.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Koan.AI.Connector.Gemini.Tests.Support;

/// <summary>
/// A real <c>AddKoan()</c> host whose Gemini Cloud provider points at an <see cref="AiWireServer"/>, with the adapter
/// resolved from it: the adapter only works inside a host, because its node (client, key, readiness) is declared by the
/// AI layer. The host is hermetic (<see cref="AiWireHost"/>), the node's model listing is answered, and every log line
/// the host writes is captured.
/// </summary>
internal sealed class GeminiHost : IAsyncDisposable
{
    private readonly AiWireHost _host;

    private GeminiHost(AiWireHost host, RecordingLoggerProvider logs)
    {
        _host = host;
        Logs = logs;
    }

    /// <summary>The host's adapter, resolved as the singleton the module registers.</summary>
    public GeminiAdapter Adapter => _host.Get<GeminiAdapter>();

    /// <summary>Every log line the host wrote.</summary>
    public RecordingLoggerProvider Logs { get; }

    /// <summary>Pushes the host as the ambient provider, for the <c>Ai</c> facade.</summary>
    public IDisposable Enter() => _host.Enter();

    /// <summary>Starts the host. <paramref name="tune"/> edits the settings (options, <c>Koan:Ai:Retry</c>);
    /// <paramref name="clock"/> replaces the host's <see cref="TimeProvider"/>.</summary>
    public static async Task<GeminiHost> Start(
        AiWireServer server,
        Action<Dictionary<string, string?>>? tune = null,
        TimeProvider? clock = null,
        string? apiKey = GeminiWire.FakeKey)
    {
        var settings = GeminiWire.HostSettings(server, apiKey);
        tune?.Invoke(settings);
        var logs = new RecordingLoggerProvider();
        var host = await AiWireHost.Start(
            settings,
            AiWireHost.DefaultEnvironment,
            services =>
            {
                services.AddSingleton<ILoggerProvider>(logs);
                if (clock is not null) services.AddSingleton(clock);
            },
            TestContext.Current.CancellationToken);
        return new GeminiHost(host, logs);
    }

    public ValueTask DisposeAsync() => _host.DisposeAsync();
}
