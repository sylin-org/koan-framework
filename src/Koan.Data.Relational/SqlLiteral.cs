using System.Text;

namespace Koan.Data.Relational;

/// <summary>
/// The sole helper that turns text that cannot be bound as a command parameter into a SQL string literal (Rel §5).
/// Single quotes are doubled so embedded text cannot terminate the literal; plain ASCII text without quotes or
/// backslashes keeps its exact spelling.
/// </summary>
public static class SqlLiteral
{
    /// <summary>
    /// Formats <paramref name="text"/> as a single-quoted SQL string literal (<c>'...'</c>).
    /// </summary>
    /// <param name="text">The text to carry; may be caller-influenced.</param>
    /// <param name="backslashEscapes">
    /// Whether the store reads <c>\</c> inside a string literal as an escape character (MySQL default SQL mode).
    /// </param>
    public static string Quote(string text, bool backslashEscapes = false)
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

    /// <summary>
    /// Formats <paramref name="text"/> as a SQL Server national-character string literal (<c>N'...'</c>).
    /// </summary>
    public static string Unicode(string text) => $"N{Quote(text)}";
}
