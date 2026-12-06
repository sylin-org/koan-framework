using AwesomeAssertions;
using Koan.Data.Relational.Mapping;
using Xunit;

namespace Koan.Data.Relational.Tests;

public sealed class SqlLiteralSpec
{
    [Fact]
    public void Quote_wraps_plain_text_and_doubles_embedded_single_quotes()
    {
        SqlLiteral.Quote("plain").Should().Be("'plain'");
        SqlLiteral.Quote(string.Empty).Should().Be("''");
        SqlLiteral.Quote("a'b''c").Should().Be("'a''b''''c'");
        SqlLiteral.Quote(@"a\b'c").Should().Be(@"'a\b''c'");
    }

    [Fact]
    public void Quote_with_backslash_escapes_doubles_backslashes_for_mysql()
    {
        SqlLiteral.Quote(@"a\b'c", backslashEscapes: true).Should().Be(@"'a\\b''c'");
    }

    [Fact]
    public void Unicode_emits_national_literal_with_quote_doubling()
    {
        SqlLiteral.Unicode("dbo").Should().Be("N'dbo'");
        SqlLiteral.Unicode("o'malley").Should().Be("N'o''malley'");
    }

    [Fact]
    public void Null_input_throws_argument_null_exception()
    {
        FluentActions.Invoking(() => SqlLiteral.Quote(null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => SqlLiteral.Unicode(null!)).Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void RelationalJsonPath_SqlLiteral_matches_SqlLiteral_Quote()
    {
        RelationalJsonPath.SqlLiteral(@"x'y\z", backslashEscapes: true)
            .Should().Be(SqlLiteral.Quote(@"x'y\z", backslashEscapes: true));
    }
}
