using System.Text.Json.Serialization;

namespace Koan.Data.Abstractions.Serialization;

/// <summary>
/// Contributes shared converters composed once into Data's single serializer options owner (data §6),
/// ordered deterministically by <see cref="Order"/> then <see cref="Id"/>.
/// </summary>
public interface IDataJsonConverterContributor
{
    int Order => 0;
    string Id { get; }
    IEnumerable<JsonConverter> Converters { get; }
}
