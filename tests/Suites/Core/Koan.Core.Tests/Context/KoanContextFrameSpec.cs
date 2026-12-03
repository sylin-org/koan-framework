using AwesomeAssertions;
using Koan.Core.Context;
using Xunit;

namespace Koan.Core.Tests.Context;

/// <summary>
/// A captured <see cref="KoanContextFrame"/> reads what the flow held when it was captured: a later push, suppression or
/// restore changes nothing it reads, and capturing allocates nothing.
/// </summary>
public sealed class KoanContextFrameSpec
{
    private sealed record Slot(string Value);
    private sealed record Other(int Value);

    [Fact]
    public void A_captured_frame_keeps_its_values_when_the_flow_changes_after()
    {
        KoanContextFrame frame;
        using (KoanContext.Push(new Slot("captured")))
        {
            frame = KoanContext.Capture();
            using (KoanContext.Push(new Slot("later")))
            using (KoanContext.Push(new Other(7)))
            using (KoanContext.Suppress<Slot>())
            {
                frame.Get<Slot>()!.Value.Should().Be("captured");
                frame.Get<Other>().Should().BeNull("it was pushed after the capture");
            }
        }

        frame.Get<Slot>()!.Value.Should().Be("captured", "the restore does not reach a captured frame");
        KoanContext.Get<Slot>().Should().BeNull();
    }

    [Fact]
    public void An_empty_flow_captures_an_empty_frame_and_capturing_allocates_nothing()
    {
        KoanContext.Capture().Get<Slot>().Should().BeNull();
        default(KoanContextFrame).Get<Slot>().Should().BeNull();

        using (KoanContext.Push(new Slot("x")))
        {
            KoanContext.Capture().Get<Slot>(); // warm
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 1_000; i++) KoanContext.Capture().Get<Slot>();
            (GC.GetAllocatedBytesForCurrentThread() - before).Should().Be(0);
        }
    }
}
