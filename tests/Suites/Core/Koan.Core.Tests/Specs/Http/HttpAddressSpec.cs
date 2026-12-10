using Koan.Core.Http;

namespace Koan.Tests.Core.Unit.Specs.Http;

/// <summary>
/// <see cref="HttpAddress"/> answers "is this an absolute http or https address" the same way on every platform. The
/// rooted-path rows are the reason it exists: on Unix <see cref="Uri.TryCreate(string, UriKind, out Uri)"/> reads
/// <c>/auth/token</c> as an absolute <c>file:</c> address, on Windows as no absolute address at all.
/// </summary>
public sealed class HttpAddressSpec
{
    [Theory]
    [InlineData("https://id.example.com")]
    [InlineData("http://localhost:5000/auth/token")]
    [InlineData("HTTPS://ID.EXAMPLE.COM/path?x=1")]
    public void An_http_or_https_address_is_absolute(string value)
    {
        HttpAddress.IsAbsolute(value).Should().BeTrue();
        HttpAddress.TryAbsolute(value, out var address).Should().BeTrue();
        address!.IsAbsoluteUri.Should().BeTrue();
    }

    [Theory]
    [InlineData("/auth/token")]
    [InlineData("/")]
    [InlineData("/api/todos?done=false")]
    [InlineData("auth/token")]
    [InlineData("file:///etc/passwd")]
    [InlineData("ftp://files.example.com/x")]
    [InlineData("urn:koan:api")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void A_rooted_path_a_relative_path_and_any_other_scheme_are_not(string? value)
    {
        HttpAddress.IsAbsolute(value).Should().BeFalse();
        HttpAddress.TryAbsolute(value, out var address).Should().BeFalse();
        address.Should().BeNull();
    }
}
