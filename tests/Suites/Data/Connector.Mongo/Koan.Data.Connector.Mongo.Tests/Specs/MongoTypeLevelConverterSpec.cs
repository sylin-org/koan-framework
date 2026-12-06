using System.Collections;
using System.Text.Json;
using System.Text.Json.Serialization;
using Koan.Core.Scope;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Connector.Mongo.Runtime;
using Koan.Data.Core.Scope;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;

namespace Koan.Data.Connector.Mongo.Tests.Specs;

/// <summary>
/// Dogfood #12: a collection or dictionary type that declares its own type-level <c>[JsonConverter]</c> is written to BSON
/// the way its converter writes it, not walked member by member as a structural array or document. Pure BSON mapping
/// through the managed write plan; no Mongo server is involved, so this runs without Docker.
/// </summary>
public sealed class MongoTypeLevelConverterSpec
{
    private const string Source = "Default";

    /// <summary>
    /// An enumerable value with no public <c>Add</c> and no enumerable constructor, so no framework collection converter
    /// claims it and only its own attribute speaks for it.
    /// </summary>
    [JsonConverter(typeof(TagSetConverter))]
    public sealed class TagSet : IEnumerable<string>
    {
        private readonly string[] _tags;
        private TagSet(string[] tags) => _tags = tags;
        public static TagSet Of(params string[] tags) => new(tags);
        public IEnumerator<string> GetEnumerator() => ((IEnumerable<string>)_tags).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>Writes the set as one comma-joined string.</summary>
    public sealed class TagSetConverter : JsonConverter<TagSet>
    {
        public override TagSet Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            TagSet.Of((reader.GetString() ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries));

        public override void Write(Utf8JsonWriter writer, TagSet value, JsonSerializerOptions options) =>
            writer.WriteStringValue(string.Join(',', value));
    }

    [JsonConverter(typeof(AttributesConverter))]
    public sealed class Attributes : Dictionary<string, string>;

    /// <summary>Writes the map as one <c>key=value;...</c> string, in key order.</summary>
    public sealed class AttributesConverter : JsonConverter<Attributes>
    {
        public override Attributes Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var attributes = new Attributes();
            foreach (var pair in (reader.GetString() ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = pair.Split('=', 2);
                attributes[parts[0]] = parts.Length > 1 ? parts[1] : "";
            }
            return attributes;
        }

        public override void Write(Utf8JsonWriter writer, Attributes value, JsonSerializerOptions options) =>
            writer.WriteStringValue(string.Join(';',
                value.OrderBy(static pair => pair.Key, StringComparer.Ordinal).Select(static pair => $"{pair.Key}={pair.Value}")));
    }

    public sealed class ConvertedProbe : Entity
    {
        public TagSet Tags { get; set; } = TagSet.Of();
        public Attributes Attrs { get; set; } = new();
        public List<string> Plain { get; set; } = [];
        public Dictionary<string, int> Counts { get; set; } = [];
    }

    public sealed class LabelBag : IEnumerable<string>
    {
        private readonly string[] _labels;
        private LabelBag(string[] labels) => _labels = labels;
        public static LabelBag Of(params string[] labels) => new(labels);
        public IEnumerator<string> GetEnumerator() => ((IEnumerable<string>)_labels).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>Registered via <see cref="JsonSerializerOptions.Converters"/> without a CLR attribute.</summary>
    public sealed class LabelBagConverter : JsonConverter<LabelBag>
    {
        public override LabelBag Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            LabelBag.Of((reader.GetString() ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries));

        public override void Write(Utf8JsonWriter writer, LabelBag value, JsonSerializerOptions options) =>
            writer.WriteStringValue(string.Join('|', value));
    }

    public sealed class OptionsConvertedProbe : Entity
    {
        public LabelBag Labels { get; set; } = LabelBag.Of();
        public List<string> Plain { get; set; } = [];
    }

    private static MongoBsonDocumentCodec<TEntity, string> CreateCodec<TEntity>(
        Action<JsonSerializerOptions>? configureJson = null)
        where TEntity : class, IEntity<string>
    {
        var services = new ServiceCollection();
        services.AddSingleton(new DataScopePlan(ScopePlan.Empty));
        using var provider = services.BuildServiceProvider();
        return new MongoBsonDocumentCodec<TEntity, string>(provider, Source, mapping: null, configureJson);
    }

    [Fact(DisplayName = "Mongo: a collection or dictionary with a type-level [JsonConverter] round-trips as its converter defines")]
    public void Type_level_converters_win_over_structural_fallbacks()
    {
        var codec = CreateCodec<ConvertedProbe>();
        var probe = new ConvertedProbe
        {
            Id = "converted",
            Tags = TagSet.Of("red", "blue"),
            Attrs = new Attributes { ["size"] = "L", ["color"] = "red" },
            Plain = ["x", "y"],
            Counts = new Dictionary<string, int> { ["a"] = 1 },
        };

        var document = codec.Write(new StoredRecord<ConvertedProbe>(probe));

        document["tags"].Should().Be(new BsonString("red,blue"),
            "the converter writes the set as one string; before the fix it was walked into a BSON array");
        document["attrs"].Should().Be(new BsonString("color=red;size=L"),
            "the converter writes the map as one string; before the fix it was walked into a BSON document");

        // Types without a converter of their own keep the native structural shapes.
        document["plain"].Should().Be(new BsonArray { "x", "y" });
        document["counts"].Should().Be(new BsonDocument("a", 1));

        var hydrated = codec.Read(document).Entity;
        hydrated.Id.Should().Be("converted");
        hydrated.Tags.Should().Equal("red", "blue");
        hydrated.Attrs.Should().Equal(new Dictionary<string, string> { ["size"] = "L", ["color"] = "red" });
        hydrated.Plain.Should().Equal("x", "y");
        hydrated.Counts.Should().Equal(new Dictionary<string, int> { ["a"] = 1 });
    }

    [Fact(DisplayName = "Mongo: a collection converter registered via JsonSerializerOptions.Converters round-trips on Write and Read")]
    public void Options_registered_collection_converter_round_trips()
    {
        var codec = CreateCodec<OptionsConvertedProbe>(options => options.Converters.Add(new LabelBagConverter()));
        var probe = new OptionsConvertedProbe
        {
            Id = "options-converted",
            Labels = LabelBag.Of("alpha", "beta"),
            Plain = ["x", "y"],
        };

        var document = codec.Write(new StoredRecord<OptionsConvertedProbe>(probe));

        document["labels"].Should().Be(new BsonString("alpha|beta"),
            "a converter registered in JsonSerializerOptions.Converters must override enumerable fallback even without [JsonConverter]");
        document["plain"].Should().Be(new BsonArray { "x", "y" });

        var hydrated = codec.Read(document).Entity;
        hydrated.Id.Should().Be("options-converted");
        hydrated.Labels.Should().Equal("alpha", "beta");
        hydrated.Plain.Should().Equal("x", "y");
    }
}
