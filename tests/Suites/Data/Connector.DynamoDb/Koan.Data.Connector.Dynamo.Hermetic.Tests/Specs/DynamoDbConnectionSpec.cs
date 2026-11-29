namespace Koan.Data.Connector.DynamoDb.Tests.Specs;

/// <summary>
/// The one connection grammar every DynamoDB entry point accepts (route resolution, the setup probe, emulator
/// adoption): <c>auto</c>, a bare http(s) URL, or the shared key/value form the AWS Emulator fixture and the S3
/// connector also use. Rejections name the key or position and never echo a value, so a secret cannot leak
/// through an error message.
/// </summary>
public sealed class DynamoDbConnectionSpec
{
    private const string Secret = "0123456789ABCDEF0123456789ABCDEF01234567";

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("auto")]
    [InlineData("AUTO")]
    public void Automatic_values_parse_to_nothing_configured(string? value)
    {
        var connection = DynamoDbConnection.Parse(value);

        connection.IsAutomatic.Should().BeTrue();
        connection.HasCredentials.Should().BeFalse();
    }

    [Fact]
    public void The_shared_emulator_form_parses_every_key()
    {
        var connection = DynamoDbConnection.Parse(
            $"Endpoint=https://127.0.0.1:54321;AccessKey=EMULATOR0123456789AB;SecretKey={Secret};Region=us-east-1;CaCertificatePath=C:\\temp\\ca.pem");

        connection.Endpoint.Should().Be("https://127.0.0.1:54321");
        connection.AccessKey.Should().Be("EMULATOR0123456789AB");
        connection.SecretKey.Should().Be(Secret);
        connection.Region.Should().Be("us-east-1");
        connection.CaCertificatePath.Should().Be("C:\\temp\\ca.pem");
        connection.HasCredentials.Should().BeTrue();
    }

    [Fact]
    public void Keys_are_case_insensitive_and_a_subset_is_legal()
    {
        var connection = DynamoDbConnection.Parse("region=eu-west-1");

        connection.Region.Should().Be("eu-west-1");
        connection.Endpoint.Should().BeNull();
        connection.HasCredentials.Should().BeFalse();
        connection.Placement.Should().Be("aws:eu-west-1");
    }

    [Fact]
    public void A_secret_containing_equals_signs_survives()
    {
        var connection = DynamoDbConnection.Parse("Endpoint=https://localhost:9297;AccessKey=AKIA;SecretKey=abc/def+gh==");

        connection.SecretKey.Should().Be("abc/def+gh==");
    }

    [Fact]
    public void A_bare_url_is_an_endpoint_only()
    {
        var connection = DynamoDbConnection.Parse("https://dynamodb.eu-west-1.amazonaws.com/");

        connection.Endpoint.Should().Be("https://dynamodb.eu-west-1.amazonaws.com");
        connection.HasCredentials.Should().BeFalse();
        connection.Region.Should().BeNull();
    }

    [Fact]
    public void Unknown_keys_reject_correctively_without_echoing_values()
    {
        var act = () => DynamoDbConnection.Parse($"Endpoint=https://127.0.0.1:1;Password={Secret}");

        act.Should().Throw<ArgumentException>()
            .WithMessage("*'Password'*")
            .Which.Message.Should().NotContain(Secret);
    }

    [Fact]
    public void Half_a_key_pair_rejects()
    {
        var act = () => DynamoDbConnection.Parse("Endpoint=https://127.0.0.1:1;AccessKey=EMULATOR0123456789AB");

        act.Should().Throw<ArgumentException>().WithMessage("*AccessKey and SecretKey*");
    }

    [Fact]
    public void A_non_http_endpoint_rejects()
    {
        var act = () => DynamoDbConnection.Parse("Endpoint=ftp://127.0.0.1:1");

        act.Should().Throw<ArgumentException>().WithMessage("*absolute http(s) URL*");
    }

    [Fact]
    public void Text_outside_the_grammar_rejects()
    {
        var act = () => DynamoDbConnection.Parse("not-a-uri");

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void A_connection_completes_from_its_fallback_and_keys_travel_as_a_pair()
    {
        var source = DynamoDbConnection.Parse("Endpoint=https://127.0.0.1:2");
        var typed = DynamoDbConnection.Create(null, "TYPEDKEY", Secret, "us-west-2", "/ca.pem");

        var merged = source.Over(typed);

        merged.Endpoint.Should().Be("https://127.0.0.1:2");
        merged.AccessKey.Should().Be("TYPEDKEY");
        merged.SecretKey.Should().Be(Secret);
        merged.Region.Should().Be("us-west-2");
        merged.CaCertificatePath.Should().Be("/ca.pem");

        var own = DynamoDbConnection.Parse($"Endpoint=https://127.0.0.1:2;AccessKey=OWN;SecretKey=OWNSECRET").Over(typed);
        own.AccessKey.Should().Be("OWN");
        own.SecretKey.Should().Be("OWNSECRET");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_blank_typed_endpoint_is_not_configured(string endpoint)
    {
        var connection = DynamoDbConnection.Create(endpoint, null, null, null, null);

        connection.Endpoint.Should().BeNull();
        connection.IsAutomatic.Should().BeTrue();
    }

    [Fact]
    public void Text_forms_never_carry_a_secret()
    {
        var connection = DynamoDbConnection.Parse($"Endpoint=https://127.0.0.1:3;AccessKey=EMULATORKEY;SecretKey={Secret}");

        connection.ToString().Should().NotContain(Secret).And.NotContain("EMULATORKEY");
        connection.Placement.Should().Be("https://127.0.0.1:3");
    }
}
