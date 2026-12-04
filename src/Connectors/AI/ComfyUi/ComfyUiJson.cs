using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Koan.AI.Connector.ComfyUi;

[JsonSerializable(typeof(JsonObject))]
[JsonSerializable(typeof(string))]
internal sealed partial class ComfyUiJson : JsonSerializerContext
{
    /// <summary>ComfyUI validation errors carry a machine code under error.type.</summary>
    internal static IEnumerable<string> ErrorCodes(string capture)
    {
        try
        {
            using var document = JsonDocument.Parse(capture);
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object &&
                error.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String &&
                type.GetString() is { Length: > 0 } code ? [code] : [];
        }
        catch (JsonException)
        {
            // A reverse proxy or the capture bound can leave a non-JSON error body.
            return [];
        }
    }
}
