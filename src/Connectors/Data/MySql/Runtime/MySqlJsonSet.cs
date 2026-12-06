using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Koan.Data.Connector.MySql.Runtime;

/// <summary>
/// A homogeneous scalar set bound as one JSON array string and read through MySQL 8.4 <c>JSON_TABLE</c>, so an
/// <c>In</c>/<c>Nin</c> or collection list of any size binds one parameter and leaves no server state (DATA-0162).
/// Text members apply explicit <c>utf8mb4_bin</c> collation so equality matches the dialect's ordinal semantics.
/// </summary>
internal static class MySqlJsonSet
{
    internal const string ColumnName = "koan_member";

    /// <summary>A <c>SELECT</c> returning column <c>koan_member</c>, or null if members are empty/mixed/unsupported.</summary>
    public static string? Select(IReadOnlyList<object?> members, Func<object?, string> bind)
    {
        if (members.Count == 0 || members[0] is not { } first) return null;
        var type = first.GetType();
        for (var index = 1; index < members.Count; index++)
            if (members[index]?.GetType() != type) return null;

        if (first is string or char or Guid or DateTimeOffset)
        {
            var textType = first is string && members.Any(static m => ((string)m!).Length > 512)
                ? "LONGTEXT"
                : "VARCHAR(512)";
            return $"SELECT {ColumnName} " +
                   $"FROM JSON_TABLE({bind(Encode(members))}, '$[*]' COLUMNS ({ColumnName} {textType} CHARACTER SET utf8mb4 COLLATE utf8mb4_bin PATH '$')) AS koan_jt";
        }

        if (first is double)
        {
            if (!members.All(static m => double.IsFinite((double)m!))) return null;
            return $"SELECT CAST(koan_m AS DOUBLE) * POW(2, koan_e1) * POW(2, koan_e2) AS {ColumnName} " +
                   $"FROM JSON_TABLE({bind(EncodeDoubles(members))}, '$[*]' COLUMNS (koan_m BIGINT PATH '$[0]', koan_e1 INT PATH '$[1]', koan_e2 INT PATH '$[2]')) AS koan_jt";
        }

        var columnType = ColumnType(type);
        if (columnType is null) return null;

        return $"SELECT {ColumnName} FROM JSON_TABLE({bind(Encode(members))}, '$[*]' COLUMNS ({ColumnName} {columnType} PATH '$')) AS koan_jt";
    }

    private static string? ColumnType(Type type) => type switch
    {
        _ when type == typeof(bool) => "TINYINT",
        _ when type == typeof(sbyte) || type == typeof(short) || type == typeof(int) || type == typeof(long) => "BIGINT",
        _ when type == typeof(byte) || type == typeof(ushort) || type == typeof(uint) || type == typeof(ulong) => "BIGINT UNSIGNED",
        _ when type == typeof(double) || type == typeof(float) => "DOUBLE",
        _ when type == typeof(decimal) => "DECIMAL(65, 30)",
        _ when type == typeof(DateTime) => "DATETIME(6)",
        _ when type == typeof(DateOnly) => "DATE",
        _ when type == typeof(TimeOnly) => "TIME(6)",
        _ => null
    };

    private static string Encode(IReadOnlyList<object?> members)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartArray();
            foreach (var member in members)
                switch (member)
                {
                    case string text: json.WriteStringValue(text); break;
                    case char character: json.WriteStringValue(character.ToString()); break;
                    case Guid id: json.WriteStringValue(id.ToString("D")); break;
                    case DateTime at: json.WriteStringValue(at.ToString("yyyy-MM-dd HH:mm:ss.ffffff", CultureInfo.InvariantCulture)); break;
                    case DateOnly day: json.WriteStringValue(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)); break;
                    case TimeOnly clock: json.WriteStringValue(clock.ToString("HH:mm:ss.ffffff", CultureInfo.InvariantCulture)); break;
                    case DateTimeOffset dto: json.WriteStringValue(dto.ToString("O", CultureInfo.InvariantCulture)); break;
                    case double number: json.WriteNumberValue(number); break;
                    case float number: json.WriteNumberValue(number); break;
                    case decimal number: json.WriteStringValue(number.ToString(CultureInfo.InvariantCulture)); break;
                    case bool flag: json.WriteNumberValue(flag ? 1 : 0); break;
                    case long number: json.WriteNumberValue(number); break;
                    case int number: json.WriteNumberValue(number); break;
                    case short number: json.WriteNumberValue(number); break;
                    case sbyte number: json.WriteNumberValue(number); break;
                    case byte number: json.WriteNumberValue(number); break;
                    case ushort number: json.WriteNumberValue(number); break;
                    case uint number: json.WriteNumberValue(number); break;
                    case ulong number: json.WriteNumberValue(number); break;
                    default: throw new NotSupportedException($"A set of {member?.GetType().Name} has no JSON form here.");
                }
            json.WriteEndArray();
        }
        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    private static string EncodeDoubles(IReadOnlyList<object?> members)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartArray();
            foreach (var member in members)
            {
                var bits = BitConverter.DoubleToInt64Bits((double)member!);
                var biased = (int)((bits >> 52) & 0x7FF);
                var fraction = bits & 0xFFFFFFFFFFFFFL;
                var mantissa = biased == 0 ? fraction : fraction | (1L << 52);
                var exp = biased == 0 ? -1074 : biased - 1075;
                var e1 = exp < -1022 ? -1022 : exp;
                var e2 = exp < -1022 ? exp + 1022 : 0;
                json.WriteStartArray();
                json.WriteNumberValue(bits < 0 ? -mantissa : mantissa);
                json.WriteNumberValue(e1);
                json.WriteNumberValue(e2);
                json.WriteEndArray();
            }
            json.WriteEndArray();
        }
        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }
}
