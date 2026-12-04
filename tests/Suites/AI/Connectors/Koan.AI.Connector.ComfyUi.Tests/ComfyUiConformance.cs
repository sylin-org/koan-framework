using System.Text.Json;
using Koan.AI.Connectors.Testing;
using Koan.Testing.Integration;

namespace Koan.AI.Connector.ComfyUi.Tests;

public sealed class ComfyUiConformance : AiConformance
{
    protected override string Node => "ai:comfyui";

    protected override void Configure(KoanIntegrationHost.Builder host, int port, string credential)
        => host.WithSetting("Koan:Ai:ComfyUi:Endpoint", $"http://127.0.0.1:{port}")
            .WithSetting("Koan:Ai:ComfyUi:DefaultCheckpoint", ChatModel)
            .WithSetting("Koan:Providers:Ai.Imagine", "comfyui");

    protected override void Answer(AiWireServer server, AiCase scenario)
    {
        if (scenario == AiCase.Models) ComfyUiWire.Setup(server);
    }
}

internal static class ComfyUiWire
{
    internal const string Checkpoints = "/object_info/CheckpointLoaderSimple";
    internal const string DefaultModel = AiConformance.ChatModel;

    internal static void Setup(AiWireServer server)
    {
        server.Handle(static request => request is { Method: "GET", Path: "/system_stats" },
            static _ => AiWireResponse.Json("""{"system":{}}"""));
        var listing = JsonSerializer.Serialize(new
        {
            CheckpointLoaderSimple = new { input = new { required = new { ckpt_name = new object[] { AiConformance.Models } } } }
        });
        server.Handle(static request => request is { Method: "GET", Path: Checkpoints },
            _ => AiWireResponse.Json(listing));
    }
}
