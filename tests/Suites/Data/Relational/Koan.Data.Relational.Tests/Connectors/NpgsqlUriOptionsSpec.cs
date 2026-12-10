using AwesomeAssertions;
using Koan.Data.Relational.Npgsql;
using Npgsql;
using Xunit;

namespace Koan.Data.Relational.Tests.Connectors;

/// <summary>
/// A PostgreSQL-wire URI carries its query options into the connection string; an unknown option is refused by
/// name and a CockroachDB URI turns TLS off only when it says so or when the host is local. Needs no server.
/// </summary>
public sealed class NpgsqlUriOptionsSpec
{
    [Theory]
    [InlineData("postgres")]
    [InlineData("postgresql")]
    [InlineData("cockroach")]
    [InlineData("cockroachdb")]
    public void Query_options_reach_the_connection_string(string scheme)
    {
        var builder = NpgsqlConnector.Build($"{scheme}://app:secret@db.example:5433/koan?sslmode=require&application_name=orders");

        builder.SslMode.Should().Be(SslMode.Require);
        builder.ApplicationName.Should().Be("orders");
        builder.Host.Should().Be("db.example");
        builder.Database.Should().Be("koan");
    }

    [Fact]
    public void An_option_Npgsql_does_not_know_is_refused_by_name()
    {
        var build = () => NpgsqlConnector.Build("postgres://db.example/koan?sslmode=require&sslroot_typo=1");

        build.Should().Throw<ArgumentException>().WithMessage("*sslroot_typo*");
    }

    [Fact]
    public void A_remote_cockroach_uri_keeps_Npgsql_TLS_default_when_silent()
    {
        NpgsqlConnector.Build("cockroach://root@crdb.example/defaultdb").SslMode
            .Should().NotBe(SslMode.Disable);
    }

    [Fact]
    public void A_loopback_cockroach_uri_disables_TLS_when_silent_and_obeys_the_uri_when_not()
    {
        NpgsqlConnector.Build("cockroach://root@localhost/defaultdb").SslMode.Should().Be(SslMode.Disable);
        NpgsqlConnector.Build("cockroach://root@127.0.0.1/defaultdb?sslmode=require").SslMode.Should().Be(SslMode.Require);
    }

    [Fact]
    public void A_remote_cockroach_uri_can_still_ask_for_TLS_off()
    {
        NpgsqlConnector.Build("cockroach://root@crdb.example/defaultdb?sslmode=disable").SslMode
            .Should().Be(SslMode.Disable);
    }
}
