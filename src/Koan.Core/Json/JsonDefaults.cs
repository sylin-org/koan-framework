using System.Text.Json;

namespace Koan.Core.Json;

public static class JsonDefaults
{
    private static readonly JsonSerializerOptions _options = CreateFrozenOptions();

    public static JsonSerializerOptions Options => _options;

    private static JsonSerializerOptions CreateFrozenOptions()
    {
        var options = KoanJson.CreateWireOptions();
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}
