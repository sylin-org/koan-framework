using System.Globalization;
using System.Text;

namespace Koan.Data.Connector.Firebird.Runtime;

/// <summary>
/// A homogeneous scalar set bound as packed chunk parameters and unpacked via pure Firebird 5 SQL (digit cross-join
/// + <c>CASE</c> + <c>SUBSTRING</c>), so an <c>In</c>/<c>Nin</c> list of any size binds far fewer parameters than
/// Firebird's 1,500 limit and leaves no server state (DATA-0162).
/// </summary>
internal static class FirebirdSetParameter
{
    internal const string ColumnName = "koan_member";

    // UTF8 connection attachments cap client string parameter descriptors at 8,191 characters (32,764 bytes).
    private const int MaxChunkChars = 8_000;
    private const int MaxItemsPerChunk = 999;
    private const int MaxStringSearchNodes = 1_000;
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Direct scalar predicate for homogeneous boolean sets so many flag conjuncts consume zero relation contexts.</summary>
    public static string? TryFormatBoolPredicate(string columnSql, IReadOnlyList<object?> members, bool negate)
    {
        if (members.Count == 0 || members[0] is not bool) return null;
        var hasTrue = false;
        var hasFalse = false;
        foreach (var member in members)
        {
            if (member is not bool flag) return null;
            if (flag) hasTrue = true;
            else hasFalse = true;
        }
        return (hasTrue, hasFalse, negate) switch
        {
            (true, true, false) => $"({columnSql} = TRUE OR {columnSql} = FALSE)",
            (true, true, true) => $"({columnSql} <> TRUE AND {columnSql} <> FALSE)",
            (true, false, false) => $"({columnSql} = TRUE)",
            (true, false, true) => $"({columnSql} <> TRUE)",
            (false, true, false) => $"({columnSql} = FALSE)",
            (false, true, true) => $"({columnSql} <> FALSE)",
            _ => null
        };
    }

    /// <summary>
    /// Builds an O(N log K) balanced binary-search <c>CASE</c> + <c>POSITION</c> predicate over delimiter-escaped
    /// OCTETS chunks so large string sets avoid Firebird's O(N*M) correlated nested-loop evaluation on <c>IN (SELECT ...)</c>.
    /// </summary>
    public static string? TryFormatStringPredicate(
        string columnSql,
        IReadOnlyList<object?> members,
        bool negate,
        Func<object?, string> bind)
    {
        if (members.Count == 0 || members[0] is not string) return null;

        var unique = new Dictionary<string, byte[]>(members.Count, StringComparer.Ordinal);
        foreach (var member in members)
        {
            if (member is not string text) return null;
            if (text.Length > 0 && text[^1] == ' ') return null;
            if (unique.ContainsKey(text)) continue;

            byte[] utf8;
            try
            {
                utf8 = StrictUtf8.GetBytes(text);
            }
            catch (EncoderFallbackException)
            {
                return null;
            }

            if (utf8.Length > 7_900 || text.Length > 7_900) return null;
            unique[text] = utf8;
        }

        var sorted = unique.ToArray();
        Array.Sort(sorted, static (a, b) => a.Value.AsSpan().SequenceCompareTo(b.Value));

        var chunks = new List<(byte[] Payload, byte[] MaxRaw)>();
        var chunkBytes = new MemoryStream(MaxChunkChars);
        chunkBytes.WriteByte(0x1F);
        byte[]? lastInChunk = null;

        foreach (var (raw, utf8) in sorted)
        {
            var escaped = EscapeDelimiterBytes(utf8);
            if (escaped.Length + 2 > 7_900) return null;

            if (chunkBytes.Length + escaped.Length + 1 > MaxChunkChars)
            {
                chunks.Add((chunkBytes.ToArray(), lastInChunk!));
                chunkBytes.SetLength(0);
                chunkBytes.WriteByte(0x1F);
            }

            chunkBytes.Write(escaped, 0, escaped.Length);
            chunkBytes.WriteByte(0x1F);
            lastInChunk = utf8;
        }
        chunks.Add((chunkBytes.ToArray(), lastInChunk!));

        if (chunks.Count * 2 - 1 > MaxStringSearchNodes) return null;

        var colOctets = $"CAST({columnSql} AS VARCHAR(32765) CHARACTER SET OCTETS)";
        var escapedCol = $"REPLACE(REPLACE({colOctets}, X'1E', X'1E1E'), X'1F', X'1E1D')";

        string BuildTree(int lo, int hi)
        {
            if (lo == hi)
                return $"POSITION(X'1F' || {escapedCol} || X'1F' IN CAST({bind(chunks[lo].Payload)} AS VARCHAR(8191) CHARACTER SET OCTETS)) > 0";

            var mid = lo + (hi - lo) / 2;
            var split = $"CAST({bind(chunks[mid].MaxRaw)} AS VARCHAR(8191) CHARACTER SET OCTETS)";
            return $"CASE WHEN {colOctets} <= {split} THEN {BuildTree(lo, mid)} ELSE {BuildTree(mid + 1, hi)} END";
        }

        var bst = BuildTree(0, chunks.Count - 1);
        return negate ? $"(NOT ({bst}))" : $"({bst})";
    }

    private static byte[] EscapeDelimiterBytes(byte[] utf8)
    {
        var extra = 0;
        foreach (var b in utf8)
        {
            if (b is 0x1E or 0x1F) extra++;
        }
        if (extra == 0) return utf8;

        var output = new byte[utf8.Length + extra];
        var pos = 0;
        foreach (var b in utf8)
        {
            if (b == 0x1E)
            {
                output[pos++] = 0x1E;
                output[pos++] = 0x1E;
            }
            else if (b == 0x1F)
            {
                output[pos++] = 0x1E;
                output[pos++] = 0x1D;
            }
            else
            {
                output[pos++] = b;
            }
        }
        return output;
    }

    /// <summary>A <c>SELECT</c> returning column <c>koan_member</c>, or null if members are empty/mixed/unsupported.</summary>
    public static string? Select(IReadOnlyList<object?> members, Func<object?, string> bind)
    {
        if (members.Count == 0 || members[0] is not { } first) return null;
        var type = first.GetType();
        for (var index = 1; index < members.Count; index++)
            if (members[index]?.GetType() != type) return null;

        if (first is bool)
            return BuildBoolSet(members);

        if (first is Guid)
            return BuildGuidSet(members, bind);

        if (first is double)
        {
            if (!members.All(static m => double.IsFinite((double)m!))) return null;
            return BuildDoubleSet(members, bind);
        }

        if (first is float or decimal or sbyte or byte or short or ushort or int or uint or long or ulong or
            DateTime or DateTimeOffset or DateOnly or TimeOnly or char or string)
        {
            return BuildPackedSet(type, members, bind);
        }

        return null;
    }

    private static string BuildBoolSet(IReadOnlyList<object?> members)
    {
        var hasTrue = false;
        var hasFalse = false;
        foreach (var member in members)
        {
            if ((bool)member!) hasTrue = true;
            else hasFalse = true;
            if (hasTrue && hasFalse) break;
        }
        return (hasTrue, hasFalse) switch
        {
            (true, true) => $"SELECT TRUE AS {ColumnName} FROM RDB$DATABASE UNION ALL SELECT FALSE AS {ColumnName} FROM RDB$DATABASE",
            (true, false) => $"SELECT TRUE AS {ColumnName} FROM RDB$DATABASE",
            _ => $"SELECT FALSE AS {ColumnName} FROM RDB$DATABASE"
        };
    }

    private static string BuildGuidSet(IReadOnlyList<object?> members, Func<object?, string> bind)
    {
        // FirebirdClient stores/binds System.Guid to CHAR(16) OCTETS in RFC 4122 big-endian order.
        const int guidsPerChunk = 250; // 250 * 32 = 8,000 ASCII chars <= 8,191 UTF8 attachment parameter limit.
        var chunks = new List<string>((members.Count + guidsPerChunk - 1) / guidsPerChunk);
        var sb = new StringBuilder(guidsPerChunk * 32);
        for (var i = 0; i < members.Count; i++)
        {
            sb.Append(((Guid)members[i]!).ToString("N"));
            if ((i + 1) % guidsPerChunk == 0 || i == members.Count - 1)
            {
                chunks.Add(sb.ToString());
                sb.Clear();
            }
        }

        var d = DigitSql(guidsPerChunk);
        var itemGen = "(SELECT d2.n * 100 + d1.n * 10 + d0.n AS idx FROM " +
                      $"{d} d2 CROSS JOIN {d} d1 CROSS JOIN {d} d0)";

        var chunkSql = BuildChunkDerivedTable(chunks, "VARCHAR(8191) CHARACTER SET ASCII", bind);
        return $"SELECT CASE WHEN g.idx * 32 + 32 <= CHAR_LENGTH(c.buf) " +
               $"THEN CAST(HEX_DECODE(SUBSTRING(c.buf FROM g.idx * 32 + 1 FOR 32)) AS CHAR(16) CHARACTER SET OCTETS) END AS {ColumnName} " +
               $"FROM ({chunkSql}) c CROSS JOIN {itemGen} g " +
               "WHERE g.idx * 32 + 32 <= CHAR_LENGTH(c.buf)";
    }

    private static string BuildDoubleSet(IReadOnlyList<object?> members, Func<object?, string> bind)
    {
        var records = new string[members.Count];
        for (var i = 0; i < members.Count; i++)
        {
            var bits = BitConverter.DoubleToInt64Bits((double)members[i]!);
            var biased = (int)((bits >> 52) & 0x7FF);
            var fraction = bits & 0xFFFFFFFFFFFFFL;
            var mantissa = biased == 0 ? fraction : fraction | (1L << 52);
            var signedMantissa = bits < 0 ? -mantissa : mantissa;
            var exp = biased == 0 ? -1074 : biased - 1075;
            var e1 = exp < -1022 ? -1022 : exp;
            var e2 = exp < -1022 ? exp + 1022 : 0;
            records[i] = string.Create(CultureInfo.InvariantCulture, $"{signedMantissa,20}|{e1,5}|{e2,5}");
        }

        const int recordLength = 32; // 20 + 1 + 5 + 1 + 5
        const int recordsPerChunk = 250; // 250 * 32 = 8,000 ASCII chars <= 8,191 UTF8 attachment parameter limit.
        var chunks = new List<string>((records.Length + recordsPerChunk - 1) / recordsPerChunk);
        var sb = new StringBuilder(recordsPerChunk * recordLength);
        for (var i = 0; i < records.Length; i++)
        {
            sb.Append(records[i]);
            if ((i + 1) % recordsPerChunk == 0 || i == records.Length - 1)
            {
                chunks.Add(sb.ToString());
                sb.Clear();
            }
        }

        var d = DigitSql(recordsPerChunk);
        var itemGen = "(SELECT d2.n * 100 + d1.n * 10 + d0.n AS idx FROM " +
                      $"{d} d2 CROSS JOIN {d} d1 CROSS JOIN {d} d0)";
        var chunkSql = BuildChunkDerivedTable(chunks, "VARCHAR(8191) CHARACTER SET ASCII", bind);
        var mExpr = "CAST(TRIM(SUBSTRING(c.buf FROM g.idx * 32 + 1 FOR 20)) AS DOUBLE PRECISION)";
        var e1Expr = "CAST(TRIM(SUBSTRING(c.buf FROM g.idx * 32 + 22 FOR 5)) AS INTEGER)";
        var e2Expr = "CAST(TRIM(SUBSTRING(c.buf FROM g.idx * 32 + 28 FOR 5)) AS INTEGER)";
        return $"SELECT CASE WHEN g.idx * 32 + 32 <= CHAR_LENGTH(c.buf) " +
               $"THEN {mExpr} * POWER(CAST(2 AS DOUBLE PRECISION), {e1Expr}) * POWER(CAST(2 AS DOUBLE PRECISION), {e2Expr}) END AS {ColumnName} " +
               $"FROM ({chunkSql}) c CROSS JOIN {itemGen} g " +
               "WHERE g.idx * 32 + 32 <= CHAR_LENGTH(c.buf)";
    }

    private static string? BuildPackedSet(Type type, IReadOnlyList<object?> members, Func<object?, string> bind)
    {
        var texts = new string[members.Count];
        for (var i = 0; i < members.Count; i++)
            texts[i] = FormatScalar(members[i]!);

        var (chunkType, castExpr) = type switch
        {
            _ when type == typeof(string) || type == typeof(char) || type == typeof(DateTimeOffset) ||
                   type == typeof(DateOnly) || type == typeof(TimeOnly) =>
                ("VARCHAR(8191) CHARACTER SET UTF8", (Func<string, string>)(raw => raw)),
            _ when type == typeof(sbyte) || type == typeof(short) || type == typeof(int) ||
                   type == typeof(byte) || type == typeof(ushort) || type == typeof(uint) ||
                   type == typeof(long) || type == typeof(ulong) =>
                ("VARCHAR(8191) CHARACTER SET ASCII", raw => $"CAST({raw} AS BIGINT)"),
            _ when type == typeof(float) =>
                ("VARCHAR(8191) CHARACTER SET ASCII", raw => $"CAST({raw} AS FLOAT)"),
            _ when type == typeof(decimal) =>
                ("VARCHAR(8191) CHARACTER SET ASCII", raw => $"CAST({raw} AS DECIMAL(38, 10))"),
            _ when type == typeof(DateTime) =>
                ("VARCHAR(8191) CHARACTER SET ASCII", raw => $"CAST({raw} AS TIMESTAMP)"),
            _ => default
        };
        if (chunkType is null || castExpr is null) return null;

        // Pack into chunks: [count:4][off_0:5][len_0:5]...[body].
        // A single string > ~8,000 chars cannot fit into a UTF8 parameter chunk alongside its header -> fall back to per-member IN.
        var chunks = new List<string>();
        var current = new List<string>(Math.Min(members.Count, MaxItemsPerChunk));
        var bodyLen = 0;
        foreach (var text in texts)
        {
            var neededWithNew = 4 + (current.Count + 1) * 10 + bodyLen + text.Length;
            if (neededWithNew > MaxChunkChars || current.Count >= MaxItemsPerChunk)
            {
                if (current.Count == 0) return null;
                chunks.Add(EncodePackedChunk(current));
                current.Clear();
                bodyLen = 0;
                if (4 + 10 + text.Length > MaxChunkChars) return null;
            }
            current.Add(text);
            bodyLen += text.Length;
        }
        if (current.Count > 0)
            chunks.Add(EncodePackedChunk(current));

        var d = DigitSql(10);
        var itemGen = "(SELECT d2.n * 100 + d1.n * 10 + d0.n AS idx FROM " +
                      $"{d} d2 CROSS JOIN {d} d1 CROSS JOIN {d} d0)";
        var chunkSql = BuildChunkDerivedTable(chunks, chunkType, bind);
        var countExpr = "CAST(SUBSTRING(c.buf FROM 1 FOR 4) AS INTEGER)";
        var offsetExpr = "CAST(SUBSTRING(c.buf FROM 5 + g.idx * 10 FOR 5) AS INTEGER)";
        var lengthExpr = "CAST(SUBSTRING(c.buf FROM 10 + g.idx * 10 FOR 5) AS INTEGER)";
        var rawExpr = $"SUBSTRING(c.buf FROM {offsetExpr} FOR {lengthExpr})";
        return $"SELECT CASE WHEN g.idx < {countExpr} THEN {castExpr(rawExpr)} END AS {ColumnName} " +
               $"FROM ({chunkSql}) c CROSS JOIN {itemGen} g " +
               $"WHERE g.idx < {countExpr}";
    }

    private static string EncodePackedChunk(List<string> items)
    {
        var count = items.Count;
        var headerLen = 4 + count * 10;
        var sb = new StringBuilder(headerLen + items.Sum(static s => s.Length));
        sb.Append(count.ToString("D4", CultureInfo.InvariantCulture));
        var offset = headerLen + 1; // Firebird SUBSTRING is 1-based.
        foreach (var item in items)
        {
            sb.Append(offset.ToString("D5", CultureInfo.InvariantCulture));
            sb.Append(item.Length.ToString("D5", CultureInfo.InvariantCulture));
            offset += item.Length;
        }
        foreach (var item in items)
            sb.Append(item);
        return sb.ToString();
    }

    private static string BuildChunkDerivedTable(List<string> chunks, string chunkType, Func<object?, string> bind)
    {
        if (chunks.Count == 1)
            return $"SELECT CAST({bind(chunks[0])} AS {chunkType}) AS buf FROM RDB$DATABASE";

        var digits = DigitSql(10);
        string indexSource;
        if (chunks.Count <= 10)
        {
            indexSource = $"SELECT d0.n AS cid FROM {digits} d0 WHERE d0.n < {chunks.Count}";
        }
        else if (chunks.Count <= 100)
        {
            indexSource = $"SELECT d1.n * 10 + d0.n AS cid FROM {digits} d1 CROSS JOIN {digits} d0 WHERE d1.n * 10 + d0.n < {chunks.Count}";
        }
        else
        {
            indexSource = $"SELECT d2.n * 100 + d1.n * 10 + d0.n AS cid FROM {digits} d2 CROSS JOIN {digits} d1 CROSS JOIN {digits} d0 WHERE d2.n * 100 + d1.n * 10 + d0.n < {chunks.Count}";
        }

        var cases = new StringBuilder("CASE ci.cid ");
        for (var i = 0; i < chunks.Count; i++)
            cases.Append("WHEN ").Append(i).Append(" THEN CAST(").Append(bind(chunks[i])).Append(" AS ").Append(chunkType).Append(") ");
        cases.Append("END AS buf");
        return $"SELECT {cases} FROM ({indexSource}) ci";
    }

    private static string DigitSql(int maxCount)
    {
        _ = maxCount;
        return "(SELECT 0 AS n FROM RDB$DATABASE UNION ALL SELECT 1 FROM RDB$DATABASE UNION ALL SELECT 2 FROM RDB$DATABASE " +
               "UNION ALL SELECT 3 FROM RDB$DATABASE UNION ALL SELECT 4 FROM RDB$DATABASE UNION ALL SELECT 5 FROM RDB$DATABASE " +
               "UNION ALL SELECT 6 FROM RDB$DATABASE UNION ALL SELECT 7 FROM RDB$DATABASE UNION ALL SELECT 8 FROM RDB$DATABASE " +
               "UNION ALL SELECT 9 FROM RDB$DATABASE)";
    }

    private static string FormatScalar(object value) => value switch
    {
        string text => text,
        char ch => ch.ToString(),
        DateTime at => at.ToString("yyyy-MM-dd HH:mm:ss.ffff", CultureInfo.InvariantCulture),
        DateTimeOffset dto => dto.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture),
        DateOnly day => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        TimeOnly clock => clock.ToString("HH:mm:ss.fffffff", CultureInfo.InvariantCulture),
        decimal dec => dec.ToString(CultureInfo.InvariantCulture),
        float single => single.ToString("G9", CultureInfo.InvariantCulture),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty
    };
}
