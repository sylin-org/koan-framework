using System.Text.Json.Nodes;
using Koan.Cache.Abstractions.Primitives;
using Koan.Cache.Serialization;
using Koan.Data.Abstractions;
using Koan.Data.Core.Model;
using Koan.Data.Core.Polymorphism;

namespace Koan.Tests.Cache.Topology.Specs;

public sealed class JsonCacheSerializerPolymorphismSpec
{
    [Fact]
    public async Task Root_typed_round_trip_restores_the_runtime_variant()
    {
        CacheMedia source = new CacheAnime
        {
            Kind = "Anime",
            Episodes = 26
        };
        var serializer = new JsonCacheSerializer();

        var cached = await serializer.SerializeAsync<CacheMedia>(
            source,
            new CacheEntryOptions(),
            CancellationToken.None);

        var payload = JsonNode.Parse(
            cached.ToText() ?? throw new InvalidDataException("JSON cache payload was empty."))!.AsObject();
        payload[EntityFamilyStorage.TypeField]?.GetValue<string>()
            .Should().Be(EntityTypeCatalog.TypeId(typeof(CacheAnime)));
        payload.First(p => string.Equals(p.Key, nameof(CacheAnime.Episodes), StringComparison.OrdinalIgnoreCase)).Value!
            .GetValue<int>().Should().Be(26);

        var restored = await serializer.DeserializeAsync<CacheMedia>(
            cached,
            CancellationToken.None);

        var anime = restored.Should().BeOfType<CacheAnime>().Which;
        anime.Kind.Should().Be("Anime");
        anime.Episodes.Should().Be(26);
    }
}

internal class CacheMedia : Entity
{
    public string Kind { get; set; } = "";
}

internal sealed class CacheAnime : CacheMedia
{
    public int? Episodes { get; set; }
}
