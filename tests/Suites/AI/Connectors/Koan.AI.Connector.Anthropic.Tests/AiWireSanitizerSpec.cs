using System.Text.Json;
using Koan.AI.Connectors.Testing;

namespace Koan.AI.Connector.Anthropic.Tests;

/// <summary>The fixture scrubbing rules every recorded live exchange of this suite passes through.</summary>
public sealed class AiWireSanitizerSpec
{
    [Theory]
    [InlineData("authorization")]
    [InlineData("Authorization")]
    [InlineData("x-api-key")]
    [InlineData("X-Api-Key")]
    [InlineData("x-goog-api-key")]
    [InlineData("X-Goog-Api-Key")]
    [InlineData("api-key")]
    [InlineData("OpenAI-Organization")]
    [InlineData("openai-project")]
    [InlineData("anthropic-organization-id")]
    [InlineData("Cookie")]
    [InlineData("set-cookie")]
    public void SanitizeHeaders_drops_credential_identity_and_cookie_headers(string name)
    {
        var sanitized = AiWireSanitizer.SanitizeHeaders(
        [
            new KeyValuePair<string, string>(name, "sk-ant-test-not-a-real-key-0001"),
            new KeyValuePair<string, string>("x-request-id", "req_123")
        ]);

        sanitized.Keys.Should().NotContain(key => string.Equals(key, name, StringComparison.OrdinalIgnoreCase));
        sanitized.Should().ContainKey("x-request-id").WhoseValue.Should().Be("req_123");
    }

    [Fact]
    public void SanitizeText_replaces_ipv4_and_ipv6_addresses()
    {
        AiWireSanitizer.SanitizeText("client 203.0.113.7 connected").Should().Be("client 0.0.0.0 connected");
        AiWireSanitizer.SanitizeText("peer 2001:db8::1 up").Should().Be("peer :: up");
        AiWireSanitizer.SanitizeText("peer 2001:0db8:85a3:0000:0000:8a2e:0370:7334 up").Should().Be("peer :: up");
    }

    [Fact]
    public void SanitizeText_leaves_times_and_source_member_ids_alone()
    {
        AiWireSanitizer.SanitizeText("at 12:30:45 via anthropic::member-1")
            .Should().Be("at 12:30:45 via anthropic::member-1");
    }

    [Fact]
    public void SanitizeQuery_masks_the_key_parameter_only()
    {
        AiWireSanitizer.SanitizeQuery("?alt=sse&key=AIzaFAKEfakeFAKEfakeFAKEfake0000000")
            .Should().Be("?alt=sse&key=[redacted]");
    }

    [Fact]
    public void SanitizeText_redacts_key_shaped_tokens_and_keeps_json_parseable()
    {
        var sanitized = AiWireSanitizer.SanitizeText("""{"note":"key sk-test-not-a-real-key-0123456789 used"}""");

        sanitized.Should().NotContain("sk-test-not-a-real-key");
        using var document = JsonDocument.Parse(sanitized);
        document.RootElement.GetProperty("note").GetString().Should().Be("key [redacted] used");
    }

    [Theory]
    [InlineData("Authorization: Bearer abc.def-ghi_jkl", "abc.def-ghi_jkl")]
    [InlineData("google AIzaSyFAKEfakeFAKEfakeFAKEfake12345 here", "AIzaSyFAKEfakeFAKEfakeFAKEfake12345")]
    [InlineData("glm 0123456789abcdef0123456789abcdef.FakeSecretValue here", "FakeSecretValue")]
    [InlineData("anthropic sk-ant-test-not-a-real-key-0001 here", "sk-ant-test-not-a-real-key-0001")]
    public void SanitizeText_redacts_bearer_google_glm_and_anthropic_keys(string text, string secret)
    {
        var sanitized = AiWireSanitizer.SanitizeText(text);

        sanitized.Should().NotContain(secret).And.Contain(AiWireSanitizer.Redacted);
    }
}
