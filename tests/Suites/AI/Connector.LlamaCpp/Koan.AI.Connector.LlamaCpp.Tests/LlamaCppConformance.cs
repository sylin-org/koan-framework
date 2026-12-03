using Koan.Testing;
using Koan.Testing.Integration;

namespace Koan.AI.Connector.LlamaCpp.Tests;

/// <summary>
/// The core layer's conformance class on the OpenAI-compatible sub-layer, through llama.cpp: the adapter is pointed at
/// a loopback port by its configured endpoint and given its key, and inherits every core spec.
/// </summary>
public sealed class LlamaCppConformance : AdapterConformance
{
    protected override string Node => "ai:llamacpp";

    protected override void Configure(KoanIntegrationHost.Builder host, int port, string credential)
        => host.WithSetting("Koan:Ai:LlamaCpp:Endpoints:0", $"http://127.0.0.1:{port}")
            .WithSetting("Koan:Ai:LlamaCpp:ApiKey", credential);
}
