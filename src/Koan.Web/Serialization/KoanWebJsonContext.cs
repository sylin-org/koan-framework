using System.Text.Json.Serialization;
using Koan.Web.Controllers;

namespace Koan.Web.Serialization;

/// <summary>
/// Source-generated <see cref="System.Text.Json"/> metadata for framework wire types such as <see cref="Problem"/>,
/// ensuring NativeAOT binaries can inspect and serialize error responses without runtime constructor-converter generation.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(Problem))]
internal sealed partial class KoanWebJsonContext : JsonSerializerContext;
