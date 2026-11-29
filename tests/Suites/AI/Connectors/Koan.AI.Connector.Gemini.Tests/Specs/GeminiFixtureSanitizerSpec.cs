using System.Text.Json;
using Koan.AI.Connectors.Testing;

namespace Koan.AI.Connector.Gemini.Tests.Specs;

/// <summary>
/// The recording proxy's scrubbing rules, carried by every connector suite that links the shared server: a recorded
/// Gemini fixture must never hold the key header, a <c>?key=</c> query, an address, or anything key-shaped.
/// </summary>
public sealed class GeminiFixtureSanitizerSpec
{
    [Theory]
    [InlineData("Authorization")]
    [InlineData("authorization")]
    [InlineData("x-api-key")]
    [InlineData("x-goog-api-key")]
    [InlineData("X-Goog-Api-Key")]
    [InlineData("api-key")]
    [InlineData("OpenAI-Organization")]
    [InlineData("OpenAI-Project")]
    [InlineData("Cookie")]
    [InlineData("Set-Cookie")]
    public void Credential_identity_and_cookie_headers_are_dropped(string header)
    {
        var sanitized = AiWireSanitizer.SanitizeHeaders(
        [
            new KeyValuePair<string, string>(header, "secret-value-123"),
            new KeyValuePair<string, string>("x-request-id", "req-42")
        ]);

        sanitized.Keys.Should().NotContain(key => string.Equals(key, header, StringComparison.OrdinalIgnoreCase));
        sanitized.Should().ContainKey("x-request-id").WhoseValue.Should().Be("req-42");
        sanitized.Values.Should().NotContain(value => value.Contains("secret-value-123", StringComparison.Ordinal));
    }

    [Fact]
    public void Addresses_are_replaced_but_times_and_member_ids_survive()
    {
        AiWireSanitizer.SanitizeText("client 203.0.113.7 connected").Should().Be("client 0.0.0.0 connected");
        AiWireSanitizer.SanitizeText("peer 2001:db8::1 ok").Should().Be("peer :: ok");
        AiWireSanitizer.SanitizeText("peer 2001:0db8:85a3:0000:0000:8a2e:0370:7334 ok").Should().Be("peer :: ok");
        AiWireSanitizer.SanitizeText("at 12:30:45 via openai::member-1").Should().Be("at 12:30:45 via openai::member-1");
    }

    [Fact]
    public void The_key_query_parameter_is_masked_and_other_parameters_survive()
        => AiWireSanitizer.SanitizeQuery("?alt=sse&key=AIzaFAKEfakeFAKEfakeFAKEfake0000000")
            .Should().Be("?alt=sse&key=[redacted]");

    [Fact]
    public void Key_shaped_tokens_inside_json_are_redacted_and_the_json_still_parses()
    {
        var sanitized = AiWireSanitizer.SanitizeText(
            """{"note":"key sk-test-not-a-real-key-0123456789 used","google":"AIzaFAKEfakeFAKEfakeFAKEfake0000000","glm":"0123456789abcdef0123456789abcdef.fakeSecretValue","auth":"Bearer fake.token.value"}""");

        sanitized.Should().NotContain("sk-test-not-a-real-key")
            .And.NotContain("AIzaFAKE")
            .And.NotContain("fakeSecretValue")
            .And.NotContain("fake.token.value");

        using var document = JsonDocument.Parse(sanitized);
        document.RootElement.GetProperty("note").GetString().Should().Be("key [redacted] used");
        document.RootElement.GetProperty("google").GetString().Should().Be("[redacted]");
        document.RootElement.GetProperty("glm").GetString().Should().Be("[redacted]");
        document.RootElement.GetProperty("auth").GetString().Should().Be("[redacted]");
    }
}
