using System.Text.Json;
using Koan.AI.Connectors.Testing;

namespace Koan.AI.Connector.OpenAI.Tests;

/// <summary>
/// The fixture scrubbing rules the live recording proxy relies on (the shared sanitizer is linked source, so each
/// connector suite proves it): credential, identity, and cookie headers are dropped regardless of case; benign headers
/// survive; IP addresses and key-shaped tokens are replaced; credential query parameters are masked.
/// </summary>
public sealed class AiWireSanitizerSpec
{
    [Theory]
    [InlineData("authorization")]
    [InlineData("Authorization")]
    [InlineData("x-api-key")]
    [InlineData("X-Goog-Api-Key")]
    [InlineData("api-key")]
    [InlineData("OpenAI-Organization")]
    [InlineData("openai-project")]
    [InlineData("Cookie")]
    [InlineData("set-cookie")]
    public void SanitizeHeaders_drops_credential_identity_and_cookie_headers_in_any_case(string header)
    {
        var sanitized = AiWireSanitizer.SanitizeHeaders(
        [
            new KeyValuePair<string, string>(header, "Bearer sk-test-not-a-real-key-0123456789"),
            new KeyValuePair<string, string>("x-request-id", "req_123abc")
        ]);

        sanitized.ContainsKey(header).Should().BeFalse();
        sanitized.Keys.Should().ContainSingle().Which.Should().Be("x-request-id");
        sanitized["x-request-id"].Should().Be("req_123abc");
    }

    [Fact]
    public void SanitizeText_replaces_ipv4_addresses()
        => AiWireSanitizer.SanitizeText("client 203.0.113.7 connected")
            .Should().Be("client 0.0.0.0 connected");

    [Theory]
    [InlineData("peer 2001:db8::1 accepted", "peer :: accepted")]
    [InlineData("peer 2001:0db8:85a3:0000:0000:8a2e:0370:7334 accepted", "peer :: accepted")]
    public void SanitizeText_replaces_ipv6_addresses(string input, string expected)
        => AiWireSanitizer.SanitizeText(input).Should().Be(expected);

    [Theory]
    [InlineData("started at 12:30:45")]
    [InlineData("member openai::member-1 is healthy")]
    [InlineData("member glm::member-1 is healthy")]
    public void SanitizeText_leaves_times_and_member_ids_alone(string input)
        => AiWireSanitizer.SanitizeText(input).Should().Be(input);

    [Fact]
    public void SanitizeQuery_masks_the_key_parameter_and_keeps_the_rest()
        => AiWireSanitizer.SanitizeQuery("?alt=sse&key=AIzaFAKEfakeFAKEfakeFAKEfake0000000")
            .Should().Be("?alt=sse&key=[redacted]");

    [Fact]
    public void SanitizeText_redacts_an_sk_token_inside_json_and_keeps_the_json_parseable()
    {
        var sanitized = AiWireSanitizer.SanitizeText("""{"note":"key sk-test-not-a-real-key-0123456789 used"}""");

        sanitized.Should().NotContain("sk-test-not-a-real-key");
        JsonDocument.Parse(sanitized).RootElement.GetProperty("note").GetString().Should().Be("key [redacted] used");
    }

    [Theory]
    [InlineData("Authorization: Bearer abc.DEF-123_xyz", "abc.DEF-123_xyz")]
    [InlineData("google key AIzaFAKEfakeFAKEfakeFAKEfake0000000 here", "AIzaFAKEfakeFAKEfakeFAKEfake0000000")]
    [InlineData("glm key 0123456789abcdef0123456789abcdef.notArealGlmSecret here", "notArealGlmSecret")]
    public void SanitizeText_redacts_bearer_google_and_glm_keys(string input, string secret)
    {
        var sanitized = AiWireSanitizer.SanitizeText(input);

        sanitized.Should().NotContain(secret);
        sanitized.Should().Contain(AiWireSanitizer.Redacted);
    }
}
