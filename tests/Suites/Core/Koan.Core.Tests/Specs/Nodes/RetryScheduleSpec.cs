using Koan.Core.Nodes;

namespace Koan.Tests.Core.Unit.Specs.Nodes;

/// <summary>The retry schedule of core layer 5.9: delays that back off to a ceiling, and an attempt limit.</summary>
public sealed class RetryScheduleSpec
{
    [Fact]
    public void A_schedule_backs_off_to_its_ceiling_and_stops_at_its_limit()
    {
        var schedule = new RetrySchedule
        {
            FirstDelay = TimeSpan.FromSeconds(1),
            MaxDelay = TimeSpan.FromSeconds(3),
            MaxAttempts = 3
        };

        schedule.Delay(1).Should().Be(TimeSpan.FromSeconds(1));
        schedule.Delay(2).Should().Be(TimeSpan.FromSeconds(2));
        schedule.Delay(3).Should().Be(TimeSpan.FromSeconds(3), "the fourth second is past the ceiling");
        schedule.Delay(4).Should().BeNull("three retries is the limit");
    }

    [Fact]
    public void A_schedule_without_a_limit_keeps_its_ceiling()
    {
        var schedule = new RetrySchedule { FirstDelay = TimeSpan.FromSeconds(2), MaxDelay = TimeSpan.FromMinutes(1) };

        schedule.Delay(1000).Should().Be(TimeSpan.FromMinutes(1));
    }

    [Fact]
    public void A_zero_first_delay_never_overflows_on_large_attempts()
    {
        var schedule = new RetrySchedule { FirstDelay = TimeSpan.Zero, MaxDelay = TimeSpan.FromMinutes(1) };

        schedule.Delay(2000).Should().Be(TimeSpan.Zero);
    }
}
