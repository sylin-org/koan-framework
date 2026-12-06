using System.Reflection;
using AwesomeAssertions;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core.Model;
using Koan.Data.Relational.Mapping;
using Koan.Data.Relational.Orchestration;
using Xunit;
using static Koan.Data.Relational.Tests.Columns.ColumnsSpecSupport;

namespace Koan.Data.Relational.Tests.Columns;

/// <summary>
/// Declared encodings (DATA-0183, 03a section 8): one row per (declaration x column family), each stating the codec id,
/// the comparisons the stored form keeps, or the refusal (B25-B29). Plus the order-preserving format rule, the zone
/// traits, Fallback validity, and the decode failure that never carries the stored value (04 section 2).
/// </summary>
public sealed class RelationalStoredEncodingSpec
{
    private const string CustomCodecId = "spec.upper.v1";
    private const string TicksCodecId = "spec.ticks.v1";
    private const string GuidCodecId = "spec.guid-text.v1";

    public static TheoryData<string, RelationalColumnFamily, string> Rows => new()
    {
        // property, family, expected: "<encoding>|<traits>[|<caveat>]" or "!<refusal code tail>".
        // <encoding> is "driver", a koan.relational.columns.<kind>.v1 kind, or "=<literal codec id>".
        { nameof(Sample.Active), RelationalColumnFamily.Text, "stored-bool-text|E" },
        { nameof(Sample.Active), RelationalColumnFamily.Unknown, "stored-bool-text|E" },
        { nameof(Sample.Active), RelationalColumnFamily.Integer, "!stored-encoding-family" },
        { nameof(Sample.Active), RelationalColumnFamily.Boolean, "!stored-encoding-family" },
        { nameof(Sample.MaybeActive), RelationalColumnFamily.Text, "stored-bool-text|E" },
        { nameof(Sample.Enabled), RelationalColumnFamily.Integer, "stored-bool-integer|E" },
        { nameof(Sample.Enabled), RelationalColumnFamily.Text, "stored-bool-text|E" },
        { nameof(Sample.Enabled), RelationalColumnFamily.Real, "!stored-encoding-family" },
        { nameof(Sample.Born), RelationalColumnFamily.Text, "stored-format|ERO" },
        { nameof(Sample.Born), RelationalColumnFamily.Unknown, "stored-format|ERO" },
        { nameof(Sample.Born), RelationalColumnFamily.Integer, "stored-format-integer|ERO" },
        { nameof(Sample.Born), RelationalColumnFamily.Timestamp, "!stored-encoding-family" },
        { nameof(Sample.Stamp), RelationalColumnFamily.Text, "stored-format|ERO" },
        { nameof(Sample.Signed), RelationalColumnFamily.Text, "stored-format|E" },
        { nameof(Sample.Signed), RelationalColumnFamily.Integer, "!stored-encoding-family" },
        { nameof(Sample.Packed), RelationalColumnFamily.Integer, "stored-format-integer|E" },
        { nameof(Sample.Offset), RelationalColumnFamily.Text, "stored-format|E" },
        // HHmm is no prefix of the sortable form; an integer stored format applies to DateTime and DateOnly only.
        { nameof(Sample.Opens), RelationalColumnFamily.Text, "stored-format|E" },
        { nameof(Sample.Opens), RelationalColumnFamily.Integer, "!stored-encoding-family" },
        { nameof(Sample.Created), RelationalColumnFamily.Integer, "stored-epoch|ERO" },
        { nameof(Sample.Created), RelationalColumnFamily.Decimal, "stored-epoch|ERO" },
        { nameof(Sample.Created), RelationalColumnFamily.Text, "!stored-encoding-family" },
        { nameof(Sample.Seen), RelationalColumnFamily.Integer, "stored-epoch|ERO" },
        { nameof(Sample.Tier), RelationalColumnFamily.Text, "driver|ERO" },
        { nameof(Sample.Tier), RelationalColumnFamily.Integer, "!stored-encoding-family" },
        { nameof(Sample.Tier), RelationalColumnFamily.Unknown, "!stored-encoding-family" },
        { nameof(Sample.Rank), RelationalColumnFamily.Integer, "enum-integer|ERO" },
        { nameof(Sample.Rank), RelationalColumnFamily.Decimal, "enum-integer|ERO" },
        { nameof(Sample.Rank), RelationalColumnFamily.Text, "stored-enum-number-text|E" },
        { nameof(Sample.Rank), RelationalColumnFamily.Boolean, "!stored-encoding-family" },
        { nameof(Sample.Huge), RelationalColumnFamily.Integer, "!type-incompatible" },
        { nameof(Sample.Status), RelationalColumnFamily.Text, "stored-enum-code|E" },
        { nameof(Sample.Status), RelationalColumnFamily.Integer, "!stored-encoding-family" },
        { nameof(Sample.Status), RelationalColumnFamily.Unknown, "!stored-encoding-family" },
        { nameof(Sample.Kind), RelationalColumnFamily.Integer, "stored-enum-code|E" },
        { nameof(Sample.Kind), RelationalColumnFamily.Text, "stored-enum-code|E" },
        { nameof(Sample.Utc), RelationalColumnFamily.Timestamp, "stored-zone|ERO" },
        { nameof(Sample.Utc), RelationalColumnFamily.Unknown, "stored-zone|E" },
        { nameof(Sample.Utc), RelationalColumnFamily.Text, "!stored-encoding-family" },
        { nameof(Sample.Utc), RelationalColumnFamily.TimestampTz, "!stored-encoding-family" },
        { nameof(Sample.Paris), RelationalColumnFamily.Timestamp, "stored-zone|E|zone-ambiguous-hour" },
        { nameof(Sample.Paris), RelationalColumnFamily.Unknown, "stored-zone|E|zone-ambiguous-hour" },
        { nameof(Sample.Note), RelationalColumnFamily.Text, "stored-null|ERO" },
        { nameof(Sample.Count), RelationalColumnFamily.Integer, "stored-null|ERO" },
        { nameof(Sample.Code), RelationalColumnFamily.Text, "stored-trim|" },
        { nameof(Sample.Code), RelationalColumnFamily.Json, "!stored-encoding-family" },
        { nameof(Sample.Padded), RelationalColumnFamily.Text, "stored-trim|" },
        { nameof(Sample.Remark), RelationalColumnFamily.Text, "stored-null|" },
        { nameof(Sample.Shout), RelationalColumnFamily.Text, "=" + CustomCodecId + "|E" },
        { nameof(Sample.Shout), RelationalColumnFamily.Json, "=" + CustomCodecId + "|E" },
        { nameof(Sample.Shout), RelationalColumnFamily.Integer, "!stored-encoding-family" },
        { nameof(Sample.Shout), RelationalColumnFamily.Unknown, "=" + CustomCodecId + "|E" },
        { nameof(Sample.Ticks), RelationalColumnFamily.Integer, "=" + TicksCodecId + "|E" },
        { nameof(Sample.Ticks), RelationalColumnFamily.Decimal, "=" + TicksCodecId + "|E" },
        { nameof(Sample.Ticks), RelationalColumnFamily.Text, "!stored-encoding-family" },
        { nameof(Sample.Token), RelationalColumnFamily.Uuid, "=" + GuidCodecId + "|E" },
        { nameof(Sample.Token), RelationalColumnFamily.Text, "!stored-encoding-family" },
        { nameof(Sample.Sorted), RelationalColumnFamily.Text, "=" + CustomCodecId + "|ERO" },
        { nameof(Sample.GoodBoolFallback), RelationalColumnFamily.Text, "stored-bool-text|E" },
        { nameof(Sample.NameFallback), RelationalColumnFamily.Text, "stored-enum-code|E" },
        { nameof(Sample.CodeFallback), RelationalColumnFamily.Text, "stored-enum-code|E" },
        { nameof(Sample.LevelFallback), RelationalColumnFamily.Integer, "enum-integer|ERO" },
        { nameof(Sample.LevelFallback), RelationalColumnFamily.Text, "stored-enum-name|E" },

        // B25: combinations that exclude each other, or a member that does not apply to the property type.
        { nameof(Sample.BoolAndFormat), RelationalColumnFamily.Text, "!stored-declaration-invalid" },
        { nameof(Sample.TrueOnly), RelationalColumnFamily.Text, "!stored-declaration-invalid" },
        { nameof(Sample.PairOnText), RelationalColumnFamily.Text, "!stored-declaration-invalid" },
        { nameof(Sample.OffsetFree), RelationalColumnFamily.Text, "!stored-declaration-invalid" },
        { nameof(Sample.FormatOnNumber), RelationalColumnFamily.Text, "!stored-declaration-invalid" },
        { nameof(Sample.EpochOnDate), RelationalColumnFamily.Integer, "!stored-declaration-invalid" },
        { nameof(Sample.EnumFormOnText), RelationalColumnFamily.Text, "!stored-declaration-invalid" },
        { nameof(Sample.ZoneOnDateTime), RelationalColumnFamily.Timestamp, "!stored-declaration-invalid" },
        { nameof(Sample.OrderWithoutCodec), RelationalColumnFamily.Text, "!stored-declaration-invalid" },
        { nameof(Sample.FallbackOnText), RelationalColumnFamily.Text, "!stored-declaration-invalid" },
        { nameof(Sample.CodeWithoutValues), RelationalColumnFamily.Text, "!stored-declaration-invalid" },
        { nameof(Sample.CodecAndTrim), RelationalColumnFamily.Text, "!stored-declaration-invalid" },
        { nameof(Sample.Duplicated), RelationalColumnFamily.Text, "!stored-declaration-invalid" },
        { nameof(Sample.Uncountable), RelationalColumnFamily.Integer, "!stored-declaration-invalid" },

        // B27: a Fallback that is none of the declared tokens, codes or member names.
        { nameof(Sample.BadBoolFallback), RelationalColumnFamily.Text, "!stored-fallback-invalid" },
        { nameof(Sample.BadEnumFallback), RelationalColumnFamily.Text, "!stored-fallback-invalid" },

        // B28: a zone the host does not know.
        { nameof(Sample.Nowhere), RelationalColumnFamily.Timestamp, "!stored-zone-unknown" },

        // B29: a custom codec Koan cannot use for the property.
        { nameof(Sample.NoConstructor), RelationalColumnFamily.Text, "!codec-type-invalid" },
        { nameof(Sample.WrongLogical), RelationalColumnFamily.Text, "!codec-type-invalid" },
        { nameof(Sample.NotCodec), RelationalColumnFamily.Text, "!codec-type-invalid" },
        { nameof(Sample.Throwing), RelationalColumnFamily.Text, "!codec-type-invalid" },
        { nameof(Sample.WriteOnly), RelationalColumnFamily.Text, "!codec-type-invalid" },
    };

    [Theory]
    [MemberData(nameof(Rows))]
    public void Each_row_of_the_declared_encoding_table_holds(string property, RelationalColumnFamily family, string expected)
    {
        var choice = Choose(property, family);

        if (expected.StartsWith('!'))
        {
            choice.Refusal.Should().Be("koan.data.columns." + expected[1..]);
            if (expected.StartsWith("!stored-", StringComparison.Ordinal) || expected == "!codec-type-invalid")
                choice.Stored.Should().NotBeNull("a B25-B29 refusal carries the values its text names");
            return;
        }

        var parts = expected.Split('|');
        choice.Refusal.Should().BeNull();
        var encoding = parts[0] switch
        {
            "driver" => RelationalColumnNames.EncodingDriver,
            var literal when literal.StartsWith('=') => literal[1..],
            var kind => $"koan.relational.columns.{kind}.v1"
        };
        choice.Encoding.Should().Be(encoding);
        choice.Shape.Should().Be(MappingValueShape.Scalar);
        var traits = parts[1];
        choice.Equatable.Should().Be(traits.Contains('E'), "equality");
        choice.Rangeable.Should().Be(traits.Contains('R'), "range");
        choice.Orderable.Should().Be(traits.Contains('O'), "order");
        choice.Aggregable.Should().BeFalse("a declared encoding never keeps Sum or Average");
        choice.CollectionQueryable.Should().BeFalse();
        choice.Caveat.Should().Be(parts.Length > 2 ? parts[2] : null);
        if (choice.Codec is { } codec) codec.LogicalType.Should().Be(Property(property).PropertyType);
    }

    [Theory]
    [InlineData("yyyyMMdd", true)]
    [InlineData("yyyy", true)]
    [InlineData("yyyy-MM-dd HH:mm", true)]
    [InlineData("yyyy-MM-ddTHH:mm:ss.fff", true)]
    [InlineData("yyyyMMddHHmmssfffffff", true)]
    [InlineData("dd/MM/yyyy", false)]
    [InlineData("MM/dd/yyyy", false)]
    [InlineData("ddMMyyyy", false)]
    [InlineData("yyyyMMddH", false)]
    [InlineData("yyyy-M-d", false)]
    [InlineData("yyyy-MM-ddTHH:mm:sszzz", false)]
    public void A_format_preserves_order_only_when_it_is_a_whole_token_prefix_of_the_sortable_form(string format, bool ordered)
    {
        RelationalStoredEncodings.PreservesOrder(format).Should().Be(ordered);
    }

    [Fact]
    public void An_order_preserving_format_ranges_and_orders_and_a_day_first_format_compares_only_for_equality()
    {
        var sortable = Choose(nameof(Sample.Born), RelationalColumnFamily.Text);
        var dayFirst = Choose(nameof(Sample.Signed), RelationalColumnFamily.Text);

        sortable.Rangeable.Should().BeTrue();
        sortable.Orderable.Should().BeTrue();
        dayFirst.Equatable.Should().BeTrue();
        dayFirst.Rangeable.Should().BeFalse("dd/MM/yyyy text does not sort like the dates it means");
        dayFirst.Orderable.Should().BeFalse();
    }

    [Fact]
    public void A_zone_without_daylight_saving_orders_and_a_daylight_saving_zone_does_not()
    {
        var utc = Choose(nameof(Sample.Utc), RelationalColumnFamily.Timestamp);
        var paris = Choose(nameof(Sample.Paris), RelationalColumnFamily.Timestamp);

        utc.Rangeable.Should().BeTrue();
        utc.Orderable.Should().BeTrue();
        utc.Caveat.Should().BeNull();
        paris.Equatable.Should().BeTrue();
        paris.Rangeable.Should().BeFalse("a repeated wall-clock hour does not order like the instants it means");
        paris.Orderable.Should().BeFalse();
        paris.Caveat.Should().Be(SchemaInvestigationCodes.Caveats.ZoneAmbiguousHour);
    }

    [Fact]
    public void The_declared_codecs_round_trip_their_stored_forms()
    {
        var boolText = Codec(nameof(Sample.Active), RelationalColumnFamily.Text);
        boolText.Encode(true).Should().Be("Y");
        boolText.Decode("N").Should().Be(false);

        var boolInteger = Codec(nameof(Sample.Enabled), RelationalColumnFamily.Integer);
        boolInteger.Encode(true).Should().Be(1L);
        boolInteger.Decode(0L).Should().Be(false);

        var digits = Codec(nameof(Sample.Born), RelationalColumnFamily.Integer);
        digits.Encode(new DateTime(2024, 1, 31)).Should().Be(20240131L);
        digits.Decode(20240131L).Should().Be(new DateTime(2024, 1, 31));

        var packed = Codec(nameof(Sample.Packed), RelationalColumnFamily.Integer);
        packed.Encode(new DateOnly(2024, 1, 5)).Should().Be(5012024L, "the integer drops the leading zero");
        packed.Decode(5012024L).Should().Be(new DateOnly(2024, 1, 5), "the leading zero is restored to the format's width");

        var epoch = Codec(nameof(Sample.Created), RelationalColumnFamily.Integer);
        epoch.Encode(new DateTime(1970, 1, 1, 0, 0, 10, DateTimeKind.Utc)).Should().Be(10L);
        epoch.Decode(10L).Should().Be(new DateTime(1970, 1, 1, 0, 0, 10, DateTimeKind.Utc));

        var code = Codec(nameof(Sample.Status), RelationalColumnFamily.Text);
        code.Encode(Coded.Active).Should().Be("A");
        code.Decode("I").Should().Be(Coded.Inactive);

        var numbered = Codec(nameof(Sample.Kind), RelationalColumnFamily.Integer);
        numbered.Encode(Numbered.Twenty).Should().Be(20L);
        numbered.Decode(10L).Should().Be(Numbered.Ten);

        var number = Codec(nameof(Sample.Rank), RelationalColumnFamily.Text);
        number.Encode(Level.High).Should().Be("2");
        number.Decode("1").Should().Be(Level.Low);

        var opens = Codec(nameof(Sample.Opens), RelationalColumnFamily.Text);
        opens.Encode(new TimeOnly(9, 5)).Should().Be("0905");
        opens.Decode("0905").Should().Be(new TimeOnly(9, 5));

        // A null token over an integer column is written as an integer, and reads back as null.
        var count = Codec(nameof(Sample.Count), RelationalColumnFamily.Integer);
        count.Encode(null).Should().Be(0);
        count.Decode(0L).Should().BeNull();
        count.Decode(5L).Should().Be(5);
    }

    [Fact]
    public void A_zone_writes_wall_time_and_reads_the_zone_offset_taking_the_standard_offset_in_an_ambiguous_hour()
    {
        var codec = Codec(nameof(Sample.Paris), RelationalColumnFamily.Timestamp);

        var wall = codec.Encode(new DateTimeOffset(2024, 7, 1, 12, 0, 0, TimeSpan.Zero)).Should().BeOfType<DateTime>().Subject;
        wall.Should().Be(new DateTime(2024, 7, 1, 14, 0, 0));
        wall.Kind.Should().Be(DateTimeKind.Unspecified);
        codec.Decode(new DateTime(2024, 7, 1, 14, 0, 0)).Should()
            .Be(new DateTimeOffset(2024, 7, 1, 14, 0, 0, TimeSpan.FromHours(2)));
        codec.Decode(new DateTime(2024, 10, 27, 2, 30, 0)).Should().BeOfType<DateTimeOffset>()
            .Which.Offset.Should().Be(TimeSpan.FromHours(1), "02:30 happens twice that night; the standard offset wins");
    }

    [Fact]
    public void A_valid_fallback_decodes_an_unrecognized_stored_value_as_its_logical_value()
    {
        Codec(nameof(Sample.GoodBoolFallback), RelationalColumnFamily.Text).Decode("?").Should().Be(false);
        Codec(nameof(Sample.GoodBoolFallback), RelationalColumnFamily.Text).Decode("Y").Should().Be(true);
        Codec(nameof(Sample.NameFallback), RelationalColumnFamily.Text).Decode("zz").Should().Be(Coded.Active);
        Codec(nameof(Sample.CodeFallback), RelationalColumnFamily.Text).Decode("zz").Should().Be(Coded.Inactive);
        Codec(nameof(Sample.LevelFallback), RelationalColumnFamily.Integer).Decode(99L).Should().Be(Level.Low);
        Codec(nameof(Sample.LevelFallback), RelationalColumnFamily.Text).Decode("nope").Should().Be(Level.Low);
    }

    public static TheoryData<string, RelationalColumnFamily, string> Unrecognized => new()
    {
        // property, family, stored value: text, or "long:<n>" / "int:<n>" for a driver number.
        { nameof(Sample.Active), RelationalColumnFamily.Text, "maybe-secret" },
        { nameof(Sample.Enabled), RelationalColumnFamily.Integer, "long:7" },
        { nameof(Sample.Born), RelationalColumnFamily.Text, "2024-13-45-secret" },
        { nameof(Sample.Born), RelationalColumnFamily.Integer, "long:20241345" },
        { nameof(Sample.Created), RelationalColumnFamily.Integer, "not-a-number-secret" },
        { nameof(Sample.Status), RelationalColumnFamily.Text, "zz-secret" },
        { nameof(Sample.Rank), RelationalColumnFamily.Text, "x9-secret" },
        { nameof(Sample.Utc), RelationalColumnFamily.Timestamp, "int:42" },
    };

    [Theory]
    [MemberData(nameof(Unrecognized))]
    public void A_decode_failure_carries_the_constant_message_and_keeps_the_stored_value_out_of_it(
        string property, RelationalColumnFamily family, string stored)
    {
        var codec = Codec(property, family);
        object raw = stored switch
        {
            _ when stored.StartsWith("long:", StringComparison.Ordinal) =>
                long.Parse(stored["long:".Length..], System.Globalization.CultureInfo.InvariantCulture),
            _ when stored.StartsWith("int:", StringComparison.Ordinal) =>
                int.Parse(stored["int:".Length..], System.Globalization.CultureInfo.InvariantCulture),
            _ => stored
        };
        var shown = Convert.ToString(raw, System.Globalization.CultureInfo.InvariantCulture)!;

        var decode = () => codec.Decode(raw);

        var error = decode.Should().Throw<StoredValueDecodeException>().Which;
        error.Should().BeAssignableTo<InvalidCastException>("T3a's InvalidCastException contract still holds");
        error.Message.Should().Be(StoredValueDecodeException.Unrecognized);
        error.Message.Should().NotContain(shown);
        error.InnerException.Should().BeNull("an inner message would reach ToString() and every log");
        error.RawValue.Should().Be(raw);
    }

    [Fact]
    public void A_hydrate_failure_names_the_row_key_and_the_column_and_never_the_stored_value()
    {
        var resolution = Resolve<Flagged>(Catalog(["id"],
            Column("id", RelationalColumnFamily.Text, nullable: false),
            Column("active", RelationalColumnFamily.Text)));
        var plan = new SpecPlan<Flagged, string>(resolution.Mapping!);
        plan.AttachColumns(resolution.Binding!);

        var hydrate = () => plan.Hydrate(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = "c-1",
            ["active"] = "SECRET\nVALUE"
        });

        var error = hydrate.Should().Throw<StoredValueException>().Which;
        error.Code.Should().Be(SchemaInvestigationCodes.StoredValueUnrecognized);
        error.Message.Should().Contain("c-1").And.Contain("active").And.NotContain("SECRET");
        error.RowKey.Should().Be("c-1");
        error.Column.Should().Be("active");
        error.StoredValue.Should().Be("SECRET\\u000aVALUE", "control characters are escaped, never raw");
        error.ToString().Should().NotContain("SECRET", "the message chain and ToString() never carry the value");
        error.InnerException.Should().BeOfType<MappingValueException>().Which.InnerException.Should().BeNull();
    }

    [Fact]
    public void A_declared_null_token_refuses_comparisons_with_null_and_a_trimmed_column_keeps_only_a_prefix_match()
    {
        var resolution = Resolve<Ledger>(Catalog(["id"],
            Column("id", RelationalColumnFamily.Text, nullable: false),
            Column("memo", RelationalColumnFamily.Text),
            Column("code", RelationalColumnFamily.Text)));
        var binding = resolution.Binding!;
        var memo = Bound(resolution, nameof(Ledger.Memo));
        var code = Bound(resolution, nameof(Ledger.Code));

        binding.Traits[memo.Id].NullComparable.Should().BeFalse();
        binding.RefuseOperator(memo, FilterOperator.Exists).Should().StartWith(SchemaInvestigationCodes.FilterUnsupported);
        binding.RefuseOperator(memo, FilterOperator.Eq, FilterValue.Of(null)).Should().StartWith(SchemaInvestigationCodes.FilterUnsupported);
        binding.RefuseOperator(memo, FilterOperator.In, FilterValue.Many(["a", null])).Should().NotBeNull();
        binding.RefuseOperator(memo, FilterOperator.Eq, FilterValue.Of("a")).Should().BeNull();

        binding.Traits[code.Id].PrefixMatchable.Should().BeTrue();
        binding.RefuseOperator(code, FilterOperator.StartsWith).Should().BeNull();
        binding.RefuseOperator(code, FilterOperator.Eq).Should().StartWith(SchemaInvestigationCodes.FilterUnsupported);
        binding.RefuseOperator(code, FilterOperator.Gt).Should().NotBeNull();
        binding.RefuseOperator(code, FilterOperator.EndsWith).Should().NotBeNull();
    }

    [Fact]
    public void Refusals_B25_to_B29_name_the_property_and_what_the_declaration_got_wrong()
    {
        var resolution = Resolve<Misdeclared>(Catalog(["id"],
            Column("id", RelationalColumnFamily.Text, nullable: false),
            Column("both", RelationalColumnFamily.Text),
            Column("wrong", RelationalColumnFamily.Text),
            Column("flag", RelationalColumnFamily.Text),
            Column("at", RelationalColumnFamily.Timestamp),
            Column("name", RelationalColumnFamily.Text)));

        resolution.Mapping.Should().BeNull();
        Refusal(resolution, nameof(Misdeclared.Both)).Should().Be(SchemaInvestigationCodes.StoredDeclarationInvalid);
        Detail(resolution, nameof(Misdeclared.Both)).Should().Contain("Format, Epoch");
        Refusal(resolution, nameof(Misdeclared.Wrong)).Should().Be(SchemaInvestigationCodes.StoredEncodingFamily);
        Detail(resolution, nameof(Misdeclared.Wrong)).Should().Contain("Epoch = Seconds").And.Contain("wrong");
        Refusal(resolution, nameof(Misdeclared.Flag)).Should().Be(SchemaInvestigationCodes.StoredFallbackInvalid);
        Detail(resolution, nameof(Misdeclared.Flag)).Should().Contain("'M'").And.Contain("Y, N");
        Refusal(resolution, nameof(Misdeclared.At)).Should().Be(SchemaInvestigationCodes.StoredZoneUnknown);
        Detail(resolution, nameof(Misdeclared.At)).Should().Contain("'Nowhere/Never'");
        Refusal(resolution, nameof(Misdeclared.Name)).Should().Be(SchemaInvestigationCodes.CodecTypeInvalid);
        Detail(resolution, nameof(Misdeclared.Name)).Should().Contain(nameof(WrongLogicalCodec));
    }

    [Fact]
    public void A_21_digit_integer_format_is_refused_at_bind_time_instead_of_overflowing_at_runtime()
    {
        var integerChoice = Choose(nameof(Sample.HighPrecisionStamp), RelationalColumnFamily.Integer);
        integerChoice.Refusal.Should().Be(SchemaInvestigationCodes.StoredEncodingFamily);

        var textChoice = Choose(nameof(Sample.HighPrecisionStamp), RelationalColumnFamily.Text);
        textChoice.Refusal.Should().BeNull();
    }

    [Fact]
    public void A_declared_null_token_matches_boxed_integral_values_across_integer_widths()
    {
        var codec = Codec(nameof(Sample.SentinelCount), RelationalColumnFamily.Integer);
        codec.Encode(null).Should().Be(-1L);
        codec.Decode(-1).Should().BeNull();
        codec.Decode((short)-1).Should().BeNull();
        codec.Decode(42).Should().Be(42L);
    }

    private static string Refusal(RelationalColumnsResolution resolution, string property) =>
        resolution.Findings.Single(finding => finding.Subject == property && finding.Severity == SchemaFindingSeverity.Refusal).Code;

    private static string Detail(RelationalColumnsResolution resolution, string property) =>
        resolution.Findings.Single(finding => finding.Subject == property && finding.Severity == SchemaFindingSeverity.Refusal).Detail;

    private static Koan.Data.Core.MappingBindingPlan Bound(RelationalColumnsResolution resolution, string property) =>
        resolution.Mapping!.Bindings.Single(binding => binding.LogicalPath.Segments.Count > 0 &&
                                                       binding.LogicalPath.Segments[0] == property);

    private static IDataMappingCodec Codec(string property, RelationalColumnFamily family)
    {
        var choice = Choose(property, family);
        choice.Refusal.Should().BeNull();
        return choice.Codec ?? throw new InvalidOperationException($"{property} on {family} chose no codec.");
    }

    private static RelationalValueChoice Choose(string property, RelationalColumnFamily family) =>
        RelationalColumnsMapping.Choose(Property(property), Column(property, family), RelationalForeignValueRules.Default,
            jsonTextQueryable: false);

    private static PropertyInfo Property(string name) =>
        typeof(Sample).GetProperty(name) ?? throw new InvalidOperationException($"Sample has no {name}.");

    public enum Level
    {
        Low = 1,
        High = 2
    }

    public enum Huge : ulong
    {
        Max = ulong.MaxValue
    }

    public enum Coded
    {
        [StoredValue("A")] Active = 1,
        [StoredValue("I")] Inactive = 2
    }

    public enum Numbered
    {
        [StoredValue("10")] Ten = 1,
        [StoredValue("20")] Twenty = 2
    }

    public enum Twins
    {
        [StoredValue("X")] First = 1,
        [StoredValue("X")] Second = 2
    }

    public sealed class UpperCodec : IDataMappingCodec
    {
        public string Id => CustomCodecId;
        public Type LogicalType => typeof(string);
        public Type PhysicalType => typeof(string);
        public bool CanEncode => true;
        public bool CanDecode => true;
        public object? Encode(object? logical) => (logical as string)?.ToUpperInvariant();
        public object? Decode(object? physical) => physical as string;
    }

    public sealed class TicksCodec : IDataMappingCodec
    {
        public string Id => TicksCodecId;
        public Type LogicalType => typeof(DateTime);
        public Type PhysicalType => typeof(long);
        public bool CanEncode => true;
        public bool CanDecode => true;
        public object? Encode(object? logical) => logical is DateTime value ? value.Ticks : null;
        public object? Decode(object? physical) => physical is long ticks ? new DateTime(ticks) : null;
    }

    public sealed class GuidTextCodec : IDataMappingCodec
    {
        public string Id => GuidCodecId;
        public Type LogicalType => typeof(string);
        public Type PhysicalType => typeof(Guid);
        public bool CanEncode => true;
        public bool CanDecode => true;
        public object? Encode(object? logical) => logical is string text ? Guid.Parse(text) : null;
        public object? Decode(object? physical) => physical is Guid value ? value.ToString("D") : null;
    }

    public sealed class NoConstructorCodec(string id) : IDataMappingCodec
    {
        public string Id => id;
        public Type LogicalType => typeof(string);
        public Type PhysicalType => typeof(string);
        public bool CanEncode => true;
        public bool CanDecode => true;
        public object? Encode(object? logical) => logical;
        public object? Decode(object? physical) => physical;
    }

    public sealed class WrongLogicalCodec : IDataMappingCodec
    {
        public string Id => "spec.wrong-logical.v1";
        public Type LogicalType => typeof(int);
        public Type PhysicalType => typeof(string);
        public bool CanEncode => true;
        public bool CanDecode => true;
        public object? Encode(object? logical) => logical;
        public object? Decode(object? physical) => physical;
    }

    public sealed class WriteOnlyCodec : IDataMappingCodec
    {
        public string Id => "spec.write-only.v1";
        public Type LogicalType => typeof(string);
        public Type PhysicalType => typeof(string);
        public bool CanEncode => true;
        public bool CanDecode => false;
        public object? Encode(object? logical) => logical;
        public object? Decode(object? physical) => physical;
    }

    public sealed class ThrowingCodec : IDataMappingCodec
    {
        public ThrowingCodec() => throw new InvalidOperationException("This codec cannot be created.");

        public string Id => "spec.throwing.v1";
        public Type LogicalType => typeof(string);
        public Type PhysicalType => typeof(string);
        public bool CanEncode => true;
        public bool CanDecode => true;
        public object? Encode(object? logical) => logical;
        public object? Decode(object? physical) => physical;
    }

    public sealed class NotACodec
    {
        public string Id => "spec.not-a-codec.v1";
    }

    public sealed class Sample : Entity
    {
        [Stored(True = "Y", False = "N")] public bool Active { get; set; }
        [Stored(True = "Y", False = "N")] public bool? MaybeActive { get; set; }
        [Stored(True = "1", False = "0")] public bool Enabled { get; set; }
        [Stored(Format = "yyyyMMdd")] public DateTime Born { get; set; }
        [Stored(Format = "yyyy-MM-dd HH:mm")] public DateTime Stamp { get; set; }
        [Stored(Format = "dd/MM/yyyy")] public DateOnly Signed { get; set; }
        [Stored(Format = "ddMMyyyy")] public DateOnly Packed { get; set; }
        [Stored(Format = "yyyy-MM-ddTHH:mm:sszzz")] public DateTimeOffset Offset { get; set; }
        [Stored(Format = "HHmm")] public TimeOnly Opens { get; set; }
        [Stored(Epoch = StoredEpoch.Seconds)] public DateTime Created { get; set; }
        [Stored(Epoch = StoredEpoch.Milliseconds)] public DateTimeOffset Seen { get; set; }
        [Stored(EnumForm = StoredEnumForm.Name)] public Level Tier { get; set; }
        [Stored(EnumForm = StoredEnumForm.Number)] public Level Rank { get; set; }
        [Stored(EnumForm = StoredEnumForm.Number)] public Huge Huge { get; set; }
        public Coded Status { get; set; }
        public Numbered Kind { get; set; }
        [Stored(Zone = "UTC")] public DateTimeOffset Utc { get; set; }
        [Stored(Zone = "Europe/Paris")] public DateTimeOffset Paris { get; set; }
        [Stored(Null = "")] public string? Note { get; set; }
        [Stored(Null = "0")] public int? Count { get; set; }
        [Stored(Null = "-01")] public long? SentinelCount { get; set; }
        [Stored(Format = "yyyyMMddHHmmssfffffff")] public DateTime HighPrecisionStamp { get; set; }
        [Stored(Trim = true)] public string Code { get; set; } = "";
        [Stored(Trim = true)] public Coded Padded { get; set; }
        [Stored(Null = "N/A", Trim = true)] public string? Remark { get; set; }
        [Stored(Codec = typeof(UpperCodec))] public string Shout { get; set; } = "";
        [Stored(Codec = typeof(UpperCodec), CodecPreservesOrder = true)] public string Sorted { get; set; } = "";
        [Stored(Codec = typeof(TicksCodec))] public DateTime Ticks { get; set; }
        [Stored(Codec = typeof(GuidTextCodec))] public string Token { get; set; } = "";
        [Stored(True = "Y", False = "N", Fallback = "N")] public bool GoodBoolFallback { get; set; }
        [Stored(Fallback = nameof(Coded.Active))] public Coded NameFallback { get; set; }
        [Stored(Fallback = "I")] public Coded CodeFallback { get; set; }
        [Stored(Fallback = nameof(Level.Low))] public Level LevelFallback { get; set; }

        [Stored(True = "Y", False = "N", Format = "yyyy")] public bool BoolAndFormat { get; set; }
        [Stored(True = "Y")] public bool TrueOnly { get; set; }
        [Stored(True = "Y", False = "N")] public string PairOnText { get; set; } = "";
        [Stored(Format = "yyyy-MM-dd")] public DateTimeOffset OffsetFree { get; set; }
        [Stored(Format = "yyyy")] public int FormatOnNumber { get; set; }
        [Stored(Epoch = StoredEpoch.Seconds)] public DateOnly EpochOnDate { get; set; }
        [Stored(EnumForm = StoredEnumForm.Name)] public string EnumFormOnText { get; set; } = "";
        [Stored(Zone = "UTC")] public DateTime ZoneOnDateTime { get; set; }
        [Stored(CodecPreservesOrder = true)] public string OrderWithoutCodec { get; set; } = "";
        [Stored(Fallback = "x")] public string FallbackOnText { get; set; } = "";
        [Stored(EnumForm = StoredEnumForm.Code)] public Level CodeWithoutValues { get; set; }
        [Stored(Codec = typeof(UpperCodec), Trim = true)] public string CodecAndTrim { get; set; } = "";
        public Twins Duplicated { get; set; }
        [Stored(Null = "none")] public int? Uncountable { get; set; }

        [Stored(True = "Y", False = "N", Fallback = "M")] public bool BadBoolFallback { get; set; }
        [Stored(Fallback = "Platinum")] public Coded BadEnumFallback { get; set; }

        [Stored(Zone = "Nowhere/Never")] public DateTimeOffset Nowhere { get; set; }

        [Stored(Codec = typeof(NoConstructorCodec))] public string NoConstructor { get; set; } = "";
        [Stored(Codec = typeof(WrongLogicalCodec))] public string WrongLogical { get; set; } = "";
        [Stored(Codec = typeof(NotACodec))] public string NotCodec { get; set; } = "";
        [Stored(Codec = typeof(ThrowingCodec))] public string Throwing { get; set; } = "";
        [Stored(Codec = typeof(WriteOnlyCodec))] public string WriteOnly { get; set; } = "";
    }

    public sealed class Flagged : Entity
    {
        [Stored(True = "Y", False = "N")] public bool Active { get; set; }
    }

    public sealed class Ledger : Entity
    {
        [Stored(Null = "")] public string? Memo { get; set; }
        [Stored(Trim = true)] public string Code { get; set; } = "";
    }

    public sealed class Misdeclared : Entity
    {
        [Stored(Format = "yyyy", Epoch = StoredEpoch.Seconds)] public DateTime Both { get; set; }
        [Stored(Epoch = StoredEpoch.Seconds)] public DateTime Wrong { get; set; }
        [Stored(True = "Y", False = "N", Fallback = "M")] public bool Flag { get; set; }
        [Stored(Zone = "Nowhere/Never")] public DateTimeOffset At { get; set; }
        [Stored(Codec = typeof(WrongLogicalCodec))] public string Name { get; set; } = "";
    }
}
