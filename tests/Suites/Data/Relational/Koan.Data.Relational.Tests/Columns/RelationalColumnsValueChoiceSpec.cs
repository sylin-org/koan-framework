using Koan.Data.Abstractions;
using System.Reflection;
using AwesomeAssertions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Relational.Mapping;
using Koan.Data.Relational.Orchestration;
using Xunit;
using static Koan.Data.Relational.Tests.Columns.ColumnsSpecSupport;

namespace Koan.Data.Relational.Tests.Columns;

/// <summary>
/// The automatic codec table (DATA-0183, 03a section 7): one row per (CLR type x column family x store rules), each
/// stating the codec, the comparisons the stored form keeps, or the refusal. Plus the decode traps: trap 9's
/// enum-integer converts through the underlying type and never quotes the value; trap 7's [Classified] string keeps no
/// comparison; ruling Q3 refuses a DateTimeOffset on a column without an offset.
/// </summary>
public sealed class RelationalColumnsValueChoiceSpec
{
    private const string Default = "default";
    private const string Sqlite = "sqlite";
    private const string Npgsql = "npgsql";

    public static TheoryData<string, RelationalColumnFamily, string, string> Rows => new()
    {
        // property, family, store rules, expected: "<encoding>|<traits>[|<caveat>]" or "!<refusal code tail>"
        { nameof(Sample.Text), RelationalColumnFamily.Text, Default, "driver|ERO" },
        { nameof(Sample.Text), RelationalColumnFamily.Json, Default, "driver|ERO" },
        { nameof(Sample.Text), RelationalColumnFamily.Unknown, Default, "driver|ERO" },
        { nameof(Sample.Text), RelationalColumnFamily.Integer, Default, "!type-incompatible" },
        { nameof(Sample.Secret), RelationalColumnFamily.Text, Sqlite, "driver||classified-foreign-readers" },
        { nameof(Sample.Secret), RelationalColumnFamily.Integer, Default, "!classified-requires-text" },
        { nameof(Sample.Flag), RelationalColumnFamily.Boolean, Default, "driver|E" },
        { nameof(Sample.Flag), RelationalColumnFamily.Unknown, Default, "driver|E" },
        { nameof(Sample.Flag), RelationalColumnFamily.Integer, Default, "bool-integer|E" },
        { nameof(Sample.Flag), RelationalColumnFamily.Text, Sqlite, "!type-incompatible" },
        { nameof(Sample.Flag), RelationalColumnFamily.Real, Default, "!type-incompatible" },
        { nameof(Sample.Flag), RelationalColumnFamily.Binary, Default, "!type-incompatible" },
        { nameof(Sample.Count), RelationalColumnFamily.Integer, Default, "driver|EROA" },
        { nameof(Sample.Count), RelationalColumnFamily.Decimal, Default, "driver|EROA" },
        { nameof(Sample.Count), RelationalColumnFamily.Unknown, Default, "driver|EROA" },
        { nameof(Sample.Count), RelationalColumnFamily.Text, Sqlite, "!type-incompatible" },
        { nameof(Sample.Ratio), RelationalColumnFamily.Real, Default, "driver|EROA" },
        { nameof(Sample.Ratio), RelationalColumnFamily.Integer, Default, "!type-incompatible" },
        { nameof(Sample.Ratio), RelationalColumnFamily.Text, Sqlite, "!type-incompatible" },
        { nameof(Sample.Amount), RelationalColumnFamily.Decimal, Default, "driver|EROA" },
        { nameof(Sample.Amount), RelationalColumnFamily.Real, Default, "driver|EROA|decimal-on-real" },
        { nameof(Sample.Amount), RelationalColumnFamily.Text, Sqlite, "driver|E|text-scalar-driver-form" },
        { nameof(Sample.Amount), RelationalColumnFamily.Text, Default, "!text-scalar-unsupported" },
        { nameof(Sample.Tier), RelationalColumnFamily.Integer, Default, "enum-integer|ERO" },
        { nameof(Sample.Tier), RelationalColumnFamily.Decimal, Default, "enum-integer|ERO" },
        { nameof(Sample.Tier), RelationalColumnFamily.Text, Default, "driver|ERO" },
        { nameof(Sample.Tier), RelationalColumnFamily.Unknown, Default, "!enum-storage-unknown" },
        { nameof(Sample.Tier), RelationalColumnFamily.Boolean, Default, "!type-incompatible" },
        { nameof(Sample.Huge), RelationalColumnFamily.Integer, Default, "!type-incompatible" },
        { nameof(Sample.Reference), RelationalColumnFamily.Uuid, Default, "driver|E" },
        { nameof(Sample.Reference), RelationalColumnFamily.Unknown, Default, "driver|E" },
        { nameof(Sample.Reference), RelationalColumnFamily.Text, Sqlite, "driver|E|guid-text-form" },
        { nameof(Sample.Reference), RelationalColumnFamily.Text, Default, "guid-text|E|guid-text-form" },
        { nameof(Sample.Reference), RelationalColumnFamily.Binary, Default, "!guid-binary-unsupported" },
        { nameof(Sample.At), RelationalColumnFamily.Timestamp, Default, "driver|ERO" },
        { nameof(Sample.At), RelationalColumnFamily.Unknown, Default, "driver|ERO" },
        { nameof(Sample.At), RelationalColumnFamily.TimestampTz, Npgsql, "datetime-utc|ERO" },
        { nameof(Sample.At), RelationalColumnFamily.TimestampTz, Default, "driver|ERO" },
        { nameof(Sample.At), RelationalColumnFamily.Date, Default, "driver|ERO|date-drops-time" },
        { nameof(Sample.At), RelationalColumnFamily.Text, Sqlite, "driver|ERO" },
        { nameof(Sample.At), RelationalColumnFamily.Text, Default, "!text-scalar-unsupported" },
        { nameof(Sample.At), RelationalColumnFamily.Integer, Default, "!temporal-integer-ambiguous" },
        { nameof(Sample.Seen), RelationalColumnFamily.TimestampTz, Npgsql, "dto-utc|ERO" },
        { nameof(Sample.Seen), RelationalColumnFamily.TimestampTz, Default, "driver|ERO" },
        { nameof(Sample.Seen), RelationalColumnFamily.Timestamp, Default, "!naive-timestamp-zone-required" },
        { nameof(Sample.Seen), RelationalColumnFamily.Unknown, Sqlite, "!naive-timestamp-zone-required" },
        { nameof(Sample.Seen), RelationalColumnFamily.Text, Sqlite, "driver|" },
        { nameof(Sample.Seen), RelationalColumnFamily.Text, Default, "!text-scalar-unsupported" },
        { nameof(Sample.Day), RelationalColumnFamily.Date, Default, "dateonly-datetime|ERO" },
        { nameof(Sample.Day), RelationalColumnFamily.Timestamp, Default, "dateonly-datetime|ERO" },
        { nameof(Sample.Day), RelationalColumnFamily.Text, Sqlite, "driver|ERO" },
        { nameof(Sample.Day), RelationalColumnFamily.Text, Default, "!text-scalar-unsupported" },
        { nameof(Sample.Clock), RelationalColumnFamily.Time, Default, "timeonly-timespan|ERO" },
        { nameof(Sample.Clock), RelationalColumnFamily.Text, Sqlite, "driver|ERO" },
        { nameof(Sample.Clock), RelationalColumnFamily.Text, Default, "!text-scalar-unsupported" },
        { nameof(Sample.Span), RelationalColumnFamily.Interval, Default, "driver|ERO" },
        { nameof(Sample.Span), RelationalColumnFamily.Time, Default, "driver|ERO" },
        { nameof(Sample.Span), RelationalColumnFamily.Integer, Default, "!timespan-unit-ambiguous" },
        { nameof(Sample.Span), RelationalColumnFamily.Text, Sqlite, "driver|E" },
        { nameof(Sample.Blob), RelationalColumnFamily.Binary, Default, "driver|E" },
        { nameof(Sample.Blob), RelationalColumnFamily.Text, Default, "!type-incompatible" },
        { nameof(Sample.Tags), RelationalColumnFamily.Json, Default, "object|C" },
        { nameof(Sample.Tags), RelationalColumnFamily.Text, Sqlite, "object|C" },
        { nameof(Sample.Tags), RelationalColumnFamily.Text, Default, "json-text|" },
        { nameof(Sample.Tags), RelationalColumnFamily.Unknown, Default, "json-text|" },
        { nameof(Sample.Tags), RelationalColumnFamily.Integer, Default, "!type-incompatible" },
        { nameof(Sample.Moments), RelationalColumnFamily.Json, Default, "object|" },
        { nameof(Sample.Address), RelationalColumnFamily.Json, Default, "object|" },
        { nameof(Sample.Letter), RelationalColumnFamily.Text, Sqlite, "!type-incompatible" },
        { nameof(Sample.Link), RelationalColumnFamily.Text, Sqlite, "!type-incompatible" },
    };

    [Theory]
    [MemberData(nameof(Rows))]
    public void Each_row_of_the_codec_table_holds(string property, RelationalColumnFamily family, string rules, string expected)
    {
        var choice = Choose(property, family, rules);

        if (expected.StartsWith('!'))
        {
            choice.Refusal.Should().Be("koan.data.columns." + expected[1..]);
            return;
        }

        var parts = expected.Split('|');
        choice.Refusal.Should().BeNull();
        var encoding = parts[0] switch
        {
            "driver" => RelationalColumnNames.EncodingDriver,
            "object" => RelationalColumnNames.EncodingDriver,
            var kind => $"koan.relational.columns.{kind}.v1"
        };
        choice.Encoding.Should().Be(encoding);
        if (parts[0] == "object") choice.Shape.Should().Be(Koan.Data.Abstractions.MappingValueShape.Object);
        else choice.Shape.Should().Be(Koan.Data.Abstractions.MappingValueShape.Scalar);
        var traits = parts[1];
        choice.Equatable.Should().Be(traits.Contains('E'), "equality");
        choice.Rangeable.Should().Be(traits.Contains('R'), "range");
        choice.Orderable.Should().Be(traits.Contains('O'), "order");
        choice.Aggregable.Should().Be(traits.Contains('A'), "sum and average");
        choice.CollectionQueryable.Should().Be(traits.Contains('C'), "collection operators");
        choice.Caveat.Should().Be(parts.Length > 2 ? parts[2] : null);
        if (choice.Codec is { } codec) codec.LogicalType.Should().Be(Property(property).PropertyType);
    }

    [Fact]
    public void Trap_7_a_classified_string_keeps_no_store_comparison()
    {
        var choice = Choose(nameof(Sample.Secret), RelationalColumnFamily.Text, Sqlite);

        choice.Equatable.Should().BeFalse("ciphertext is not deterministic");
        choice.Rangeable.Should().BeFalse();
        choice.Orderable.Should().BeFalse();
        choice.Caveat.Should().Be(SchemaInvestigationCodes.Caveats.ClassifiedForeignReaders);
    }

    [Fact]
    public void Trap_6_a_guid_primary_key_orders_and_seeks_in_store_order_and_a_plain_guid_compares_only_for_equality()
    {
        var key = RelationalColumnsMapping.Choose(Property(nameof(Sample.Reference)),
            Column("Id", RelationalColumnFamily.Text), RelationalForeignValueRules.Default, false, isKey: true);
        var uuidKey = RelationalColumnsMapping.Choose(Property(nameof(Sample.Reference)),
            Column("Id", RelationalColumnFamily.Uuid), RelationalForeignValueRules.Default, false, isKey: true);
        var plain = Choose(nameof(Sample.Reference), RelationalColumnFamily.Text, Default);

        foreach (var choice in new[] { key, uuidKey })
        {
            choice.Equatable.Should().BeTrue();
            choice.Rangeable.Should().BeTrue();
            choice.Orderable.Should().BeTrue();
            choice.Caveat.Should().Be(SchemaInvestigationCodes.Caveats.GuidKeyStoreOrder);
        }
        plain.Equatable.Should().BeTrue();
        plain.Rangeable.Should().BeFalse();
        plain.Orderable.Should().BeFalse();
    }

    [Fact]
    public void Ruling_Q3_a_DateTimeOffset_on_a_timestamp_or_an_untyped_column_is_refused()
    {
        foreach (var rules in new[] { Default, Sqlite, Npgsql })
        {
            Choose(nameof(Sample.Seen), RelationalColumnFamily.Timestamp, rules).Refusal
                .Should().Be(SchemaInvestigationCodes.NaiveTimestampZoneRequired);
            Choose(nameof(Sample.Seen), RelationalColumnFamily.Unknown, rules).Refusal
                .Should().Be(SchemaInvestigationCodes.NaiveTimestampZoneRequired, "an untyped column gives no offset guarantee");
        }
    }

    [Fact]
    public void Trap_9_enum_integer_decodes_through_the_underlying_type()
    {
        var codec = new RelationalEnumIntegerCodec(typeof(Level));

        codec.Decode(2L).Should().Be(Level.High, "a driver long reaches an int enum");
        codec.Decode(1).Should().Be(Level.Low);
        codec.Encode(Level.High).Should().Be(2L);
        codec.Id.Should().Be("koan.relational.columns.enum-integer.v1");
    }

    [Fact]
    public void Trap_9_an_out_of_range_or_undefined_value_is_an_invalid_cast_not_an_argument_error()
    {
        var narrow = new RelationalEnumIntegerCodec(typeof(Small));
        var level = new RelationalEnumIntegerCodec(typeof(Level));

        var overflow = () => narrow.Decode(300L);
        var undefined = () => level.Decode(7L);

        overflow.Should().Throw<InvalidCastException>();
        undefined.Should().Throw<InvalidCastException>();
    }

    [Fact]
    public void Trap_9_a_codec_failure_never_carries_the_stored_value()
    {
        var codec = new RelationalEnumIntegerCodec(typeof(Level));

        var decode = () => codec.Decode("x");

        var error = decode.Should().Throw<InvalidCastException>().Which;
        for (Exception? current = error; current is not null; current = current.InnerException)
            current.Message.Should().NotContain("x", "a stored value never reaches a message, inner ones included");
        error.InnerException.Should().BeNull();
    }

    [Fact]
    public void Trap_9_flags_combinations_decode_and_undefined_bits_are_refused()
    {
        var codec = new RelationalEnumIntegerCodec(typeof(Rights));

        codec.Decode(3L).Should().Be(Rights.Read | Rights.Write);
        codec.Decode(0L).Should().Be(Rights.None);
        var stray = () => codec.Decode(8L);
        stray.Should().Throw<InvalidCastException>();
    }

    [Fact]
    public void A_nullable_property_keeps_its_exact_type_on_the_codec_and_decodes_null()
    {
        var choice = Choose(nameof(Sample.MaybeTier), RelationalColumnFamily.Integer, Default);

        var codec = choice.Codec!;
        codec.LogicalType.Should().Be(typeof(Level?));
        codec.Decode(null).Should().BeNull();
        var nonNullable = () => new RelationalEnumIntegerCodec(typeof(Level)).Decode(DBNull.Value);
        nonNullable.Should().Throw<InvalidCastException>();
    }

    [Fact]
    public void Bool_integer_accepts_zero_and_one_only()
    {
        var codec = new RelationalBoolIntegerCodec(typeof(bool));

        codec.Encode(true).Should().Be(1L);
        codec.Encode(false).Should().Be(0L);
        codec.Decode(1L).Should().Be(true);
        codec.Decode(0).Should().Be(false);
        var two = () => codec.Decode(2L);
        two.Should().Throw<InvalidCastException>().Which.Message.Should().NotContain("2");
    }

    private static RelationalValueChoice Choose(string property, RelationalColumnFamily family, string rules) =>
        RelationalColumnsMapping.Choose(
            Property(property),
            Column(property, family),
            rules switch
            {
                Sqlite => new RelationalForeignValueRules { DriverWritesTextScalars = true },
                Npgsql => new RelationalForeignValueRules { TimestampTzRequiresUtc = true },
                _ => RelationalForeignValueRules.Default
            },
            jsonTextQueryable: rules == Sqlite);

    private static PropertyInfo Property(string name) =>
        typeof(Sample).GetProperty(name) ?? throw new InvalidOperationException($"Sample has no {name}.");

    public enum Level
    {
        Low = 1,
        High = 2
    }

    public enum Small : byte
    {
        One = 1
    }

    public enum Huge : ulong
    {
        Max = ulong.MaxValue
    }

    [Flags]
    public enum Rights
    {
        None = 0,
        Read = 1,
        Write = 2
    }

    public sealed class Address
    {
        public string Street { get; set; } = "";
    }

    public sealed class Sample : IEntity<string>
    {
        public string Id { get; set; } = "";
        public string Text { get; set; } = "";
        [Classified("pii")] public string Secret { get; set; } = "";
        public bool Flag { get; set; }
        public int Count { get; set; }
        public double Ratio { get; set; }
        public decimal Amount { get; set; }
        public Level Tier { get; set; }
        public Level? MaybeTier { get; set; }
        public Huge Huge { get; set; }
        public Guid Reference { get; set; }
        public DateTime At { get; set; }
        public DateTimeOffset Seen { get; set; }
        public DateOnly Day { get; set; }
        public TimeOnly Clock { get; set; }
        public TimeSpan Span { get; set; }
        public byte[] Blob { get; set; } = [];
        public List<string> Tags { get; set; } = [];
        public List<DateTimeOffset> Moments { get; set; } = [];
        public Address Address { get; set; } = new();
        public char Letter { get; set; }
        public Uri? Link { get; set; }
    }
}
