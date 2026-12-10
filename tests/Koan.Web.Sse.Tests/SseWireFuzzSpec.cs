using AwesomeAssertions;
using Koan.Web.Sse;
using Koan.Web.Sse.Formatting;
using Xunit;

namespace Koan.Web.Sse.Tests;

/// <summary>
/// WEB-0084 over seeded hostile text: whatever a person supplies for data, event name, id or comment, the wire holds
/// only the frame the sender built. A single-line field with a line break is refused; data is the one field that may
/// span lines, and each of its lines is a data line. The seed is fixed so a failure reproduces.
/// </summary>
public sealed class SseWireFuzzSpec
{
    private const int Seed = 20261209;
    private const int Rounds = 5000;

    private static readonly string[] Pieces =
    {
        "a", "Z", "0", " ", ":", "data: ", "event: ", "id: ", "retry: 1", ": ", "\n", "\r", "\r\n", "\u0085", "\u2028",
        "\u2029", "\0", "\t", "\uFEFF", "\ud83d\ude00", "x\ny", "{\"k\":1}",
    };

    private static readonly string[] AllowedPrefixes = { ": ", "event: ", "id: ", "retry: ", "data: " };

    [Fact]
    public void Hostile_data_only_ever_becomes_data_lines()
    {
        var random = new Random(Seed);
        for (var round = 0; round < Rounds; round++)
        {
            var data = Hostile(random);

            var wire = SseFormatter.ToWireFormat(new SseEnvelope(null, data));

            wire.Should().NotContain("\r", "a CR in the output would be read as a line end by the reader");
            wire.Should().EndWith("\n\n");
            var lines = wire[..^2].Split('\n');
            lines.Should().OnlyContain(line => line.StartsWith("data: ", StringComparison.Ordinal), $"data {Show(data)} must not begin another field");
            string.Join('\n', lines.Select(line => line["data: ".Length..])).Should().Be(data.Replace("\r\n", "\n").Replace("\r", "\n"));
        }
    }

    [Fact]
    public void A_single_line_field_is_refused_with_a_line_break_and_otherwise_stays_one_field()
    {
        var random = new Random(Seed + 1);
        for (var round = 0; round < Rounds; round++)
        {
            var name = random.Next(3) == 0 ? null : Hostile(random);
            var id = random.Next(3) == 0 ? null : Hostile(random);
            var comment = random.Next(3) == 0 ? null : Hostile(random);
            var data = Hostile(random);
            var envelope = new SseEnvelope(name, data, id, TimeSpan.FromMilliseconds(random.Next(-5, 5000)), comment);

            if (HasBreak(name) || HasBreak(id) || HasBreak(comment))
            {
                var format = () => SseFormatter.ToWireFormat(envelope);
                format.Should().Throw<ArgumentException>($"a line break in {Show(name)} / {Show(id)} / {Show(comment)} would begin another field");
                continue;
            }

            var wire = SseFormatter.ToWireFormat(envelope);

            wire.Should().NotContain("\r");
            wire.Should().EndWith("\n\n");
            var lines = wire[..^2].Split('\n');
            lines.Should().OnlyContain(line => AllowedPrefixes.Any(prefix => line.StartsWith(prefix, StringComparison.Ordinal)));
            lines.Count(line => line.StartsWith("event: ", StringComparison.Ordinal)).Should().BeLessThanOrEqualTo(1);
            lines.Count(line => line.StartsWith("id: ", StringComparison.Ordinal)).Should().BeLessThanOrEqualTo(1);
            lines.Count(line => line.StartsWith("retry: ", StringComparison.Ordinal)).Should().BeLessThanOrEqualTo(1);
        }
    }

    private static bool HasBreak(string? value) => value is not null && value.AsSpan().IndexOfAny('\r', '\n') >= 0;

    private static string Show(string? value) => value is null ? "null" : value.Replace("\r", "\\r").Replace("\n", "\\n");

    private static string Hostile(Random random)
    {
        var count = random.Next(0, 12);
        return string.Concat(Enumerable.Range(0, count).Select(_ => Pieces[random.Next(Pieces.Length)]));
    }
}
