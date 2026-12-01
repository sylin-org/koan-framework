using Koan.Data.Core.Mapping.Runtime;

namespace Koan.Tests.Data.Core.Specs.SchemaInvestigation;

/// <summary>
/// DATA-0183 Core read conversions (03a section 7, ruling Q3): driver temporal forms a column Koan did not write may
/// return reach their properties, a DateTime reaches a DateTimeOffset only when it is UTC, and the conversions that
/// existed before are unchanged.
/// </summary>
public sealed class MappingValueConversionReadSpec
{
    private static readonly DateTime Instant = new(2026, 11, 29, 13, 45, 30, DateTimeKind.Utc);

    [Fact]
    public void A_utc_datetime_reads_as_a_datetimeoffset_at_offset_zero()
    {
        var value = MappingValueConversion.To(Instant, typeof(DateTimeOffset));

        value.Should().BeOfType<DateTimeOffset>();
        var offset = (DateTimeOffset)value!;
        offset.Offset.Should().Be(TimeSpan.Zero);
        offset.UtcDateTime.Should().Be(Instant);

        MappingValueConversion.To(Instant, typeof(DateTimeOffset?)).Should().Be(new DateTimeOffset(Instant));
    }

    [Theory]
    [InlineData(DateTimeKind.Unspecified)]
    [InlineData(DateTimeKind.Local)]
    public void A_naive_or_local_datetime_never_reads_as_a_datetimeoffset(DateTimeKind kind)
    {
        var naive = DateTime.SpecifyKind(Instant, kind);

        var act = () => MappingValueConversion.To(naive, typeof(DateTimeOffset));

        act.Should().Throw<InvalidCastException>("Koan never assumes a zone (ruling Q3)");
    }

    [Fact]
    public void Driver_temporal_forms_reach_dateonly_timeonly_and_datetime()
    {
        MappingValueConversion.To(Instant, typeof(DateOnly)).Should().Be(new DateOnly(2026, 11, 29));
        MappingValueConversion.To(new TimeSpan(13, 45, 30), typeof(TimeOnly)).Should().Be(new TimeOnly(13, 45, 30));

        var fromOffset = MappingValueConversion.To(new DateTimeOffset(2026, 11, 29, 15, 45, 30, TimeSpan.FromHours(2)), typeof(DateTime));
        fromOffset.Should().Be(Instant);
        ((DateTime)fromOffset!).Kind.Should().Be(DateTimeKind.Utc);
    }

    [Fact]
    public void Existing_conversions_are_unchanged()
    {
        var guid = Guid.Parse("8b1d2c6e-2f4a-4d7e-9a0b-3c5d6e7f8a9b");
        MappingValueConversion.To(guid.ToString(), typeof(Guid)).Should().Be(guid);
        MappingValueConversion.To(42L, typeof(int)).Should().Be(42);
        MappingValueConversion.To("2026-11-29", typeof(DateOnly)).Should().Be(new DateOnly(2026, 11, 29));
        MappingValueConversion.To(null, typeof(int?)).Should().BeNull();
        MappingValueConversion.To(Instant, typeof(DateTime)).Should().Be(Instant);

        var act = () => MappingValueConversion.To(null, typeof(int));
        act.Should().Throw<InvalidCastException>();
    }
}
