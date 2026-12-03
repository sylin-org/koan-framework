using System.Globalization;

namespace Koan.Data.Abstractions.Annotations;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class ExpiresAfterAttribute : Attribute, IEntityDeclaration
{
    public TimeSpan Duration { get; }

    public ExpiresAfterAttribute(int seconds)
    {
        if (seconds < 0)
            throw new ArgumentOutOfRangeException(nameof(seconds), seconds, "TTL expiration duration cannot be negative.");
        Duration = TimeSpan.FromSeconds(seconds);
    }

    public ExpiresAfterAttribute(string duration)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(duration);
        Duration = ParseDuration(duration);
    }

    private static TimeSpan ParseDuration(string duration)
    {
        var trimmed = duration.Trim();
        if (TryParseCompactDuration(trimmed, out var compact))
        {
            if (compact < TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(duration), duration, "TTL expiration duration cannot be negative.");
            return compact;
        }

        if (TimeSpan.TryParse(trimmed, CultureInfo.InvariantCulture, out var parsed))
        {
            if (parsed < TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(duration), duration, "TTL expiration duration cannot be negative.");
            return parsed;
        }

        throw new FormatException(
            $"Invalid ExpiresAfter duration '{duration}'. Use compact units like '30s', '15m', '24h', '7d', '1h30m', or a TimeSpan format.");
    }

    private static bool TryParseCompactDuration(string input, out TimeSpan result)
    {
        result = TimeSpan.Zero;
        if (input.Length == 0 || !char.IsAsciiDigit(input[0]))
            return false;

        var total = TimeSpan.Zero;
        var index = 0;
        while (index < input.Length)
        {
            while (index < input.Length && char.IsWhiteSpace(input[index])) index++;
            if (index >= input.Length) break;

            var numStart = index;
            while (index < input.Length && (char.IsAsciiDigit(input[index]) || input[index] == '.'))
                index++;

            if (index == numStart || index >= input.Length)
                return false;

            if (!double.TryParse(input.AsSpan(numStart, index - numStart), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value))
                return false;

            var unitStart = index;
            while (index < input.Length && char.IsAsciiLetter(input[index]))
                index++;

            var unit = input[unitStart..index].ToLowerInvariant();
            total += unit switch
            {
                "ms" => TimeSpan.FromMilliseconds(value),
                "s" => TimeSpan.FromSeconds(value),
                "m" => TimeSpan.FromMinutes(value),
                "h" => TimeSpan.FromHours(value),
                "d" => TimeSpan.FromDays(value),
                _ => throw new FormatException($"Unknown duration unit '{unit}' in '{input}'. Expected ms, s, m, h, or d.")
            };
        }

        result = total;
        return true;
    }
}
