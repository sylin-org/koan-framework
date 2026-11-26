using System.Text.Json;
using System.Text.Json.Serialization;
using Koan.Data.Abstractions;

namespace Koan.Data.Core.Direct;

internal static class JsonSettings
{
    public static readonly JsonSerializerOptions Default = CreateDefault();

    private static JsonSerializerOptions CreateDefault()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,
            Converters = { EnumStorageEncoding.ConverterFactory }
        };
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}
