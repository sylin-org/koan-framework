using System.Text.Json.Serialization;

namespace AotRelational;

/// <summary>
/// Source-generated System.Text.Json metadata for the fixture's Entities so ILC compiles native
/// <c>JsonPropertyInfo&lt;T&gt;</c> instantiations for value-type properties such as <see cref="AotStage"/>.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(Note))]
[JsonSerializable(typeof(LegacyItem))]
[JsonSerializable(typeof(AotProject))]
[JsonSerializable(typeof(Koan.Data.Core.Model.RelationshipGraph<AotProject>))]
[JsonSerializable(typeof(AotTask))]
[JsonSerializable(typeof(AotComment))]
[JsonSerializable(typeof(AotSession))]
[JsonSerializable(typeof(AotReceipt))]
internal sealed partial class AotJsonContext : JsonSerializerContext;
