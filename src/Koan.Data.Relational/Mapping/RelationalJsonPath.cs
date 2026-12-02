using System.Text;

namespace Koan.Data.Relational.Mapping;

/// <summary>
/// The one place a JSON path, or any other caller-influenced text, becomes part of a SQL statement (DATA-0187).
///
/// <para>A path cannot ride a parameter: it appears in index and generated-column expressions, and several stores
/// require it to be a literal. A path segment may be a dictionary key, which is caller text. So two escapings always
/// apply, in this order, and every relational dialect needs both: the segment is escaped for the path grammar, and
/// the finished path is escaped for the SQL string literal that carries it. Doing either one per dialect is how a
/// quote in a key came to close a literal on four stores at once.</para>
///
/// <para>What is shared lives here. What differs stays with the dialect: PostgreSQL addresses a path as a text array
/// and builds its own path text; MySQL reads a backslash inside a string literal as an escape; SQL Server matches a
/// label against the raw text of the stored member name. Each of those is one argument here, not a second
/// implementation.</para>
/// </summary>
public static class RelationalJsonPath
{
    /// <summary>
    /// The path text <c>$."a"."b"</c> for <paramref name="segments"/>: every segment a quoted label. SQLite, DuckDB,
    /// SQL Server and MySQL all read this grammar. Not yet safe to place in statement text; pass it through
    /// <see cref="SqlLiteral"/> or use <see cref="Literal"/>.
    /// </summary>
    /// <param name="segments">The path segments; any of them may be caller text.</param>
    /// <param name="storedSpelling">
    /// How the store matches a label against a member name. <see langword="false"/>: it unescapes both, so the label
    /// carries the name itself with <c>\</c> and <c>"</c> backslash-escaped. <see langword="true"/>: it compares the
    /// label with the name's raw text in the stored document (SQL Server), so the label is the name exactly as
    /// <see cref="RelationalStructuredValueCodec.StoredMemberName"/> wrote it.
    /// </param>
    public static string Text(IEnumerable<string> segments, bool storedSpelling = false)
    {
        ArgumentNullException.ThrowIfNull(segments);
        var path = new StringBuilder("$");
        foreach (var segment in segments)
        {
            path.Append(".\"");
            if (storedSpelling)
            {
                path.Append(RelationalStructuredValueCodec.StoredMemberName(segment));
            }
            else
            {
                foreach (var ch in segment)
                {
                    if (ch is '\\' or '"') path.Append('\\');
                    path.Append(ch);
                }
            }
            path.Append('"');
        }
        return path.ToString();
    }

    /// <summary>
    /// <see cref="Text"/> as a quoted SQL string literal, quotes included, ready for statement text.
    /// </summary>
    /// <param name="segments">The path segments; any of them may be caller text.</param>
    /// <param name="backslashEscapes">The store reads <c>\</c> inside a string literal as an escape (MySQL).</param>
    /// <param name="storedSpelling">The store matches a label against the stored raw member name (SQL Server).</param>
    public static string Literal(
        IEnumerable<string> segments,
        bool backslashEscapes = false,
        bool storedSpelling = false) =>
        SqlLiteral(Text(segments, storedSpelling), backslashEscapes);

    /// <summary>
    /// <paramref name="text"/> as a quoted SQL string literal, quotes included: a quote is doubled, so nothing inside
    /// the text can close the literal. Plain ASCII text without a quote or backslash comes back exactly as
    /// <c>'text'</c>, so the expressions an existing database already holds keep their spelling.
    /// </summary>
    /// <param name="text">The text to carry; may be caller text.</param>
    /// <param name="backslashEscapes">The store reads <c>\</c> inside a string literal as an escape (MySQL).</param>
    public static string SqlLiteral(string text, bool backslashEscapes = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        var literal = new StringBuilder(text.Length + 2);
        literal.Append('\'');
        foreach (var ch in text)
        {
            if (ch == '\'') literal.Append('\'');
            else if (ch == '\\' && backslashEscapes) literal.Append('\\');
            literal.Append(ch);
        }
        literal.Append('\'');
        return literal.ToString();
    }
}
