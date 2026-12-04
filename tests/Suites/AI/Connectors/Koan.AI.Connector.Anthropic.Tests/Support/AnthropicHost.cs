using Koan.AI.Connectors.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Koan.AI.Connector.Anthropic.Tests.Support;

/// <summary>
/// A real <c>AddKoan()</c> host whose Anthropic Cloud provider points at an <see cref="AiWireServer"/>, with the
/// adapter resolved from it: the adapter only works inside a host, because its node (client, key, readiness) is
/// declared by the AI layer. The environment key is pinned off for the host's life, the node's model-listing probe is
/// answered, and every log line the host writes is captured.
/// </summary>
internal sealed class AnthropicHost : IAsyncDisposable
{
    private readonly EnvironmentVariableScope _environment;
    private readonly AiWireHost _host;

    private AnthropicHost(EnvironmentVariableScope environment, AiWireHost host, CapturingLoggerProvider logs)
    {
        _environment = environment;
        _host = host;
        Logs = logs;
    }

    /// <summary>The host's adapter, resolved as the singleton the module registers.</summary>
    public AnthropicAdapter Adapter => _host.Get<AnthropicAdapter>();

    /// <summary>Every log line the host wrote.</summary>
    public CapturingLoggerProvider Logs { get; }

    public T Get<T>() where T : notnull => _host.Get<T>();

    /// <summary>Starts the host. <paramref name="tune"/> edits the settings (options, <c>Koan:Ai:Retry</c>);
    /// <paramref name="clock"/> replaces the host's <see cref="TimeProvider"/>.</summary>
    public static async Task<AnthropicHost> Start(
        AiWireServer server,
        Action<Dictionary<string, string?>>? tune = null,
        TimeProvider? clock = null,
        string? apiKey = AnthropicWire.FakeKey)
    {
        var environment = new EnvironmentVariableScope(AnthropicWire.ApiKeyVariable, null);
        try
        {
            server.Handle(
                static exchange => exchange.Path == AnthropicWire.ModelsPath,
                static _ => AiWireResponse.Json("""{"data":[{"id":"claude-wire-test-model","display_name":"Wire"},{"id":"claude-sonnet-4-6","display_name":"Claude Sonnet"}]}"""));

            var settings = AnthropicWire.HostSettings(server, apiKey);
            tune?.Invoke(settings);
            var logs = new CapturingLoggerProvider();
            var host = await AiWireHost.Start(
                settings,
                AiWireHost.DefaultEnvironment,
                services =>
                {
                    services.AddSingleton<ILoggerProvider>(logs);
                    if (clock is not null)
                    {
                        services.AddSingleton(clock);
                    }
                },
                TestContext.Current.CancellationToken);
            return new AnthropicHost(environment, host, logs);
        }
        catch
        {
            environment.Dispose();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        _environment.Dispose();
    }
}
