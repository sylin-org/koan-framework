using System.Collections;
using System.Runtime.Serialization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Koan.Core.Json;

namespace Koan.Core.Tests.Specs.Json;

/// <summary>
/// ARCH-0150 / Decision A: the Koan enum and additive-collection converters handle value types without closing a
/// generic converter over them at runtime, while keeping every wire form they produced before.
/// </summary>
public sealed class KoanJsonValueTypeConverterSpec
{
    public enum Phase
    {
        Open = 0,
        [EnumMember(Value = "in-progress")] InProgress = 1,
        [JsonStringEnumMemberName("done-now")] Done = 2,
    }

    [Flags]
    public enum Rights
    {
        None = 0,
        Read = 1,
        Write = 2,
        Execute = 4,
    }

    public sealed class Envelope
    {
        public Phase Phase { get; set; }
        public Phase? Maybe { get; set; }
        public Rights Rights { get; set; }
        public Dictionary<Phase, int> Counts { get; set; } = new();
        public List<Phase> History { get; set; } = new();
        public object? Boxed { get; set; }
    }

    public sealed class Scores : IEnumerable<int>
    {
        private readonly List<int> _values = [];
        public void Add(int value) => _values.Add(value);
        public IEnumerator<int> GetEnumerator() => _values.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public sealed class SeededScores : IEnumerable<int>
    {
        private readonly List<int> _values = [99];
        public void Add(int value) => _values.Add(value);
        public void Clear() => _values.Clear();
        public IEnumerator<int> GetEnumerator() => _values.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public sealed class UnclearableScores : IEnumerable<int>
    {
        private readonly List<int> _values = [99];
        public void Add(int value) => _values.Add(value);
        public IEnumerator<int> GetEnumerator() => _values.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public sealed class FrozenPhases(IEnumerable<Phase> values) : IEnumerable<Phase>
    {
        private readonly Phase[] _values = values.ToArray();
        public IEnumerator<Phase> GetEnumerator() => ((IEnumerable<Phase>)_values).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public sealed class Board
    {
        public Scores Scores { get; set; } = new();
        public SeededScores Seeded { get; set; } = new();
        public FrozenPhases Frozen { get; set; } = new([]);
    }

    public sealed class UnclearableBoard
    {
        public UnclearableScores Scores { get; set; } = new();
    }

    [Fact]
    public void Enum_converters_are_not_runtime_generic_instantiations()
    {
        var options = KoanJson.CreateWireOptions();
        var enumConverter = new KoanEnumJsonConverterFactory(allowIntegerValues: true).CreateConverter(typeof(Phase), options);
        enumConverter.GetType().IsGenericType.Should().BeFalse();
        enumConverter.CanConvert(typeof(Phase)).Should().BeTrue();

        var additive = KoanAdditiveCollectionConverterFactory.Instance;
        additive.CreateConverter(typeof(Scores), options).GetType().IsGenericType.Should().BeFalse();
        additive.CreateConverter(typeof(FrozenPhases), options).GetType().IsGenericType.Should().BeFalse();
    }

    [Fact]
    public void Enum_wire_forms_use_names_aliases_flags_nullable_and_dictionary_keys()
    {
        var options = KoanJson.CreateWireOptions();
        var envelope = new Envelope
        {
            Phase = Phase.InProgress,
            Maybe = Phase.Done,
            Rights = Rights.Read | Rights.Write,
            Counts = new() { [Phase.InProgress] = 2, [Phase.Open] = 1 },
            History = [Phase.Open, Phase.Done],
            Boxed = Phase.Done,
        };

        var json = JsonSerializer.Serialize(envelope, options);
        var node = JsonNode.Parse(json)!;

        node["phase"]!.GetValue<string>().Should().Be("in-progress");
        node["maybe"]!.GetValue<string>().Should().Be("done-now");
        node["rights"]!.GetValue<string>().Should().Be("Read, Write");
        node["counts"]!["in-progress"]!.GetValue<int>().Should().Be(2);
        node["counts"]!["Open"]!.GetValue<int>().Should().Be(1);
        node["history"]!.AsArray().Select(static n => n!.GetValue<string>()).Should().Equal("Open", "done-now");
        node["boxed"]!.GetValue<string>().Should().Be("done-now");

        var back = JsonSerializer.Deserialize<Envelope>(json, options)!;
        back.Phase.Should().Be(Phase.InProgress);
        back.Maybe.Should().Be(Phase.Done);
        back.Rights.Should().Be(Rights.Read | Rights.Write);
        back.Counts.Should().BeEquivalentTo(new Dictionary<Phase, int> { [Phase.InProgress] = 2, [Phase.Open] = 1 });
        back.History.Should().Equal(Phase.Open, Phase.Done);
    }

    [Fact]
    public void Enum_reads_accept_declared_names_aliases_case_insensitively_and_null_for_nullable()
    {
        var options = KoanJson.CreateWireOptions();

        var parsed = JsonSerializer.Deserialize<Envelope>(
            """{"phase":"INPROGRESS","maybe":null,"rights":"write, execute","history":["In-Progress","Done"]}""", options)!;

        parsed.Phase.Should().Be(Phase.InProgress);
        parsed.Maybe.Should().BeNull();
        parsed.Rights.Should().Be(Rights.Write | Rights.Execute);
        parsed.History.Should().Equal(Phase.InProgress, Phase.Done);

        var omitted = JsonNode.Parse(JsonSerializer.Serialize(new Envelope { Maybe = null }, options))!;
        omitted.AsObject().ContainsKey("maybe").Should().BeFalse();
        omitted["phase"]!.GetValue<string>().Should().Be("Open");
        omitted["rights"]!.GetValue<string>().Should().Be("None");
    }

    [Fact]
    public void Integer_tokens_follow_the_factory_switch_and_numeric_strings_are_always_refused()
    {
        var numeric = JsonSerializer.Deserialize<Envelope>("""{"phase":2,"maybe":1}""", KoanJson.CreateWireOptions())!;
        numeric.Phase.Should().Be(Phase.Done);
        numeric.Maybe.Should().Be(Phase.InProgress);

        var admission = KoanJson.CreateAdmissionOptions();
        FluentActions.Invoking(() => JsonSerializer.Deserialize<Envelope>("""{"phase":2}""", admission))
            .Should().Throw<JsonException>();
        FluentActions.Invoking(() => JsonSerializer.Deserialize<Envelope>("""{"phase":"2"}""", KoanJson.CreateWireOptions()))
            .Should().Throw<JsonException>();
        FluentActions.Invoking(() => JsonSerializer.Deserialize<Envelope>("""{"phase":null}""", KoanJson.CreateWireOptions()))
            .Should().Throw<JsonException>();
    }

    [Fact]
    public void Unnamed_enum_values_are_refused_on_write()
    {
        FluentActions.Invoking(() => JsonSerializer.Serialize(new Envelope { Phase = (Phase)42 }, KoanJson.CreateWireOptions()))
            .Should().Throw<JsonException>();
        FluentActions.Invoking(() => JsonSerializer.Serialize(new Envelope { Rights = (Rights)8 }, KoanJson.CreateWireOptions()))
            .Should().Throw<JsonException>();
    }

    [Fact]
    public void Additive_collections_of_value_type_elements_round_trip_and_replace_seeded_values()
    {
        var options = KoanJson.CreateWireOptions();
        var board = new Board
        {
            Scores = new Scores { 1, 2, 3 },
            Frozen = new FrozenPhases([Phase.Open, Phase.InProgress]),
        };
        board.Seeded.Add(7);

        var json = JsonSerializer.Serialize(board, options);
        var node = JsonNode.Parse(json)!;
        node["scores"]!.AsArray().Select(static n => n!.GetValue<int>()).Should().Equal(1, 2, 3);
        node["seeded"]!.AsArray().Select(static n => n!.GetValue<int>()).Should().Equal(99, 7);
        node["frozen"]!.AsArray().Select(static n => n!.GetValue<string>()).Should().Equal("Open", "in-progress");

        var back = JsonSerializer.Deserialize<Board>("""{"scores":[4,5],"seeded":[6],"frozen":["done-now"]}""", options)!;
        back.Scores.Should().Equal(4, 5);
        back.Seeded.Should().Equal(6);
        back.Frozen.Should().Equal(Phase.Done);
    }

    [Fact]
    public void Seeded_value_type_collection_without_Clear_refuses_instead_of_appending()
    {
        FluentActions.Invoking(() => JsonSerializer.Deserialize<UnclearableBoard>("""{"scores":[1]}""", KoanJson.CreateWireOptions()))
            .Should().Throw<JsonException>()
            .WithMessage("*Clear()*");
    }
}
