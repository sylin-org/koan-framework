using AwesomeAssertions;
using Koan.Data.Core.Model;
using Koan.Data.Cutover.Runtime;
using Xunit;

namespace Koan.Data.Cutover.Tests;

/// <summary>
/// The verified cutover compares canonical bytes. A DateTime of Kind Unspecified is a UTC wall clock, so a naive source
/// timestamp equals the same ticks read back from a BSON date (always Utc); nothing else is loosened.
/// </summary>
public sealed class CanonicalDateTimeSpec
{
    private static readonly DateTime Wall = new(2026, 3, 4, 5, 6, 7, DateTimeKind.Unspecified);

    public sealed class Stamped : Entity
    {
        public DateTime When { get; set; }
        public DateTime? Maybe { get; set; }
        public string Text { get; set; } = string.Empty;
    }

    private static byte[] Bytes(Stamped value) => CanonicalEntityWriter.Write("root", value);

    [Fact]
    public void Unspecified_and_utc_with_equal_ticks_are_equal()
    {
        var naive = new Stamped { Id = "a", When = Wall, Maybe = Wall };
        var utc = new Stamped
        {
            Id = "a",
            When = DateTime.SpecifyKind(Wall, DateTimeKind.Utc),
            Maybe = DateTime.SpecifyKind(Wall, DateTimeKind.Utc),
        };
        Bytes(naive).Should().Equal(Bytes(utc));
    }

    [Fact]
    public void Different_ticks_still_differ()
    {
        var left = new Stamped { Id = "a", When = Wall };
        var right = new Stamped { Id = "a", When = Wall.AddTicks(1) };
        Bytes(left).Should().NotEqual(Bytes(right));
    }

    [Fact]
    public void Strings_are_never_treated_as_dates()
    {
        var left = new Stamped { Id = "a", Text = "2026-03-04T05:06:07" };
        var right = new Stamped { Id = "a", Text = "2026-03-04T05:06:07Z" };
        Bytes(left).Should().NotEqual(Bytes(right));
    }
}
