using System.Text.Json.Serialization;

namespace Koan.Storage.Connector.Local;

/// <summary>
/// One key's instance, <c>&lt;container&gt;/names/&lt;key&gt;.koan.json</c>: the key, the name as the caller gave it
/// (metadata, never a lookup), the blob it names, and what was written. <c>names/</c> is the store's truth.
/// </summary>
/// <remarks>The blob's length and extension are copied here so a read, a stat or a listing reads one record.</remarks>
internal sealed record LocalInstance(
    string Key,
    string Given,
    string Sha256,
    long Length,
    string? Extension,
    string? ContentType,
    DateTimeOffset Changed);

/// <summary>
/// One blob's record, <c>&lt;sha256&gt;.koan.json</c> beside its bytes: the length, the first writer's content type and
/// extension, and how many instances name it, a count kept as a cache of <c>names/</c> that the sweep corrects.
/// </summary>
internal sealed record LocalBlob(string Sha256, long Length, string? Extension, string? ContentType, int Instances);

[JsonSerializable(typeof(LocalInstance))]
[JsonSerializable(typeof(LocalBlob))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
internal sealed partial class LocalJson : JsonSerializerContext;
