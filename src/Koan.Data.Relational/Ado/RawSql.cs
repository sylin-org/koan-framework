using System.Collections.Frozen;

namespace Koan.Data.Relational.Ado;

/// <summary>
/// The text rule under a raw provider query (<c>QueryRaw</c> / <c>CountRaw</c>). A raw query is an expert escape hatch
/// for trusted callers, not a sanitizer for request text; this is the floor beneath it, so one call cannot become
/// several statements and a mistake fails with the correction instead of reaching the engine.
/// </summary>
public static class RawSql
{
    private static readonly FrozenSet<string> ForbiddenKeywords = FrozenSet.ToFrozenSet(
    [
        "INSERT", "UPDATE", "DELETE", "MERGE", "DROP", "CREATE", "ALTER", "TRUNCATE",
        "EXEC", "EXECUTE", "INTO", "BULK", "WRITETEXT", "UPDATETEXT", "DBCC",
        "GRANT", "REVOKE", "DENY", "BACKUP", "RESTORE", "RECONFIGURE", "SHUTDOWN",
        "KILL", "WAITFOR", "OPENROWSET", "OPENDATASOURCE", "ATTACH", "DETACH",
        "COPY", "CALL", "PRAGMA", "VACUUM"
    ], StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Requires <paramref name="sql"/> to be a single statement by refusing the statement separator <c>;</c> (and NUL)
    /// wherever it appears. A separator inside a literal or a comment is refused too: telling those apart means lexing
    /// the dialect, and a lexer that disagrees with the engine is how a second statement gets through. A value that
    /// contains <c>;</c> travels as a parameter.
    /// </summary>
    /// <exception cref="NotSupportedException">The text could carry more than one statement.</exception>
    public static void RequireSingleStatement(string sql)
    {
        ArgumentNullException.ThrowIfNull(sql);
        if (sql.AsSpan().IndexOfAny(';', '\0') < 0) return;
        throw new NotSupportedException(
            "A raw query runs as exactly one statement, so its text must not contain ';' or NUL. " +
            "Remove the separator and pass literal values as parameters (@name) instead of inlining them.");
    }

    /// <summary>
    /// Requires <paramref name="sql"/> to have balanced parentheses outside string literals, quoted/bracketed/backtick
    /// identifiers, and SQL comments.
    /// </summary>
    public static void RequireBalancedParentheses(string sql)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ScanSql(sql, isPredicateFragment: true, rejectMutatingTokens: false);
    }

    /// <summary>
    /// WEB-0074 defense-in-depth for dialects (such as T-SQL) that execute multi-statement batches without a semicolon
    /// or inside savepoints. Requires <see cref="RequireSingleStatement"/>, refuses unclosed literals/identifiers/comments,
    /// enforces parenthesis balance, and rejects batch separators (<c>GO</c> on its own line) and mutating/procedural/admin keywords.
    /// </summary>
    public static void RequireReadOnlyBatchFence(string sql, bool isPredicateFragment = false)
    {
        RequireSingleStatement(sql);
        ScanSql(sql, isPredicateFragment, rejectMutatingTokens: true);
    }

    private static void ScanSql(string sql, bool isPredicateFragment, bool rejectMutatingTokens)
    {
        var depth = 0;
        var i = 0;
        var length = sql.Length;
        var lineHasNonWhitespaceToken = false;

        while (i < length)
        {
            var c = sql[i];

            if (c is '\r' or '\n')
            {
                lineHasNonWhitespaceToken = false;
                i++;
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            // Line comment: -- ...\n
            if (c == '-' && i + 1 < length && sql[i + 1] == '-')
            {
                i += 2;
                while (i < length && sql[i] != '\n') i++;
                continue;
            }

            // Block comment: /* ... */
            if (c == '/' && i + 1 < length && sql[i + 1] == '*')
            {
                i += 2;
                var closed = false;
                while (i + 1 < length)
                {
                    if (sql[i] == '*' && sql[i + 1] == '/')
                    {
                        i += 2;
                        closed = true;
                        break;
                    }
                    i++;
                }
                if (!closed)
                    throw new NotSupportedException("A raw read-only query cannot contain an unclosed block comment.");
                continue;
            }

            // Single-quoted string literal: '...' with '' escape
            if (c == '\'')
            {
                lineHasNonWhitespaceToken = true;
                i = ScanDelimited(sql, i + 1, '\'', "string literal");
                continue;
            }

            // Double-quoted identifier: "..." with "" escape
            if (c == '"')
            {
                lineHasNonWhitespaceToken = true;
                i = ScanDelimited(sql, i + 1, '"', "quoted identifier");
                continue;
            }

            // Bracketed identifier: [...] with ]] escape
            if (c == '[')
            {
                lineHasNonWhitespaceToken = true;
                i = ScanDelimited(sql, i + 1, ']', "bracketed identifier");
                continue;
            }

            // Backtick identifier: `...` with `` escape
            if (c == '`')
            {
                lineHasNonWhitespaceToken = true;
                i = ScanDelimited(sql, i + 1, '`', "backtick identifier");
                continue;
            }

            if (c == '(')
            {
                lineHasNonWhitespaceToken = true;
                depth++;
                i++;
                continue;
            }

            if (c == ')')
            {
                lineHasNonWhitespaceToken = true;
                depth--;
                if (depth < 0)
                    throw new NotSupportedException(
                        "A raw read-only query cannot close an unmatched parenthesis.");
                i++;
                continue;
            }

            if (IsWordChar(c))
            {
                var start = i;
                while (i < length && IsWordChar(sql[i])) i++;
                if (rejectMutatingTokens)
                {
                    var isParameter = start > 0 && sql[start - 1] is '@' or '$';
                    if (!isParameter)
                    {
                        var word = sql.AsSpan(start, i - start);
                        if (!lineHasNonWhitespaceToken &&
                            word.Equals("GO", StringComparison.OrdinalIgnoreCase) &&
                            IsEndOfGoLine(sql, i))
                        {
                            throw new NotSupportedException(
                                "A raw read-only query cannot contain a 'GO' batch separator.");
                        }

                        if (ForbiddenKeywords.Contains(sql[start..i]))
                            throw new NotSupportedException(
                                $"A raw read-only query cannot contain the mutating or administrative keyword '{sql[start..i].ToUpperInvariant()}'.");
                    }
                }
                lineHasNonWhitespaceToken = true;
                continue;
            }

            lineHasNonWhitespaceToken = true;
            i++;
        }

        if (isPredicateFragment && depth != 0)
            throw new NotSupportedException(
                "A raw read-only predicate fragment must have balanced parentheses.");
    }

    private static int ScanDelimited(string sql, int start, char closing, string kind)
    {
        var i = start;
        var length = sql.Length;
        while (i < length)
        {
            if (sql[i] == closing)
            {
                if (i + 1 < length && sql[i + 1] == closing)
                {
                    i += 2;
                    continue;
                }
                return i + 1;
            }
            i++;
        }
        throw new NotSupportedException($"A raw read-only query cannot contain an unclosed {kind}.");
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static bool IsEndOfGoLine(string sql, int afterGo)
    {
        var i = afterGo;
        var length = sql.Length;
        // Skip horizontal whitespace and optional numeric repeat count (e.g., GO 5)
        while (i < length && sql[i] is ' ' or '\t') i++;
        if (i < length && char.IsAsciiDigit(sql[i]))
        {
            while (i < length && char.IsAsciiDigit(sql[i])) i++;
            while (i < length && sql[i] is ' ' or '\t') i++;
        }
        if (i >= length || sql[i] is '\r' or '\n') return true;
        if (sql[i] == '-' && i + 1 < length && sql[i + 1] == '-') return true;
        return false;
    }
}
