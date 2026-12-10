using AwesomeAssertions;
using Koan.Web.Auth.Infrastructure;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Koan.Web.Auth.Tests;

/// <summary>
/// SEC-0029 over seeded hostile input: whatever text arrives as a return target, the landing is a local path that
/// cannot be read as another host, or an absolute http(s) URL on an allow-listed origin and under its path, in the
/// ASCII form that was compared; and resolving never throws. The seed is fixed so a failure reproduces.
/// </summary>
public sealed class ReturnUrlPolicyFuzzSpec
{
    private const int Seed = 20261209;
    private const int Rounds = 20000;
    private const string Fallback = "/home";

    private static readonly string[] AllowList = { "https://app.example", "https://partner.example.com/cb" };

    private static readonly string[] Pieces =
    {
        "/", "//", "\\", "/\\", "%2F", "%2f", "%5C", "%5c", "%252F", "%255C", "%2E", "%2e%2e", "..", ".", "/..", "/./",
        "http://", "https://", "HTTPS://", "javascript:", "data:", "ftp://", "app.example", "partner.example.com",
        "evil.example", "app.example.evil.com", "\uFF41\uFF50\uFF50.example", "xn--", "@", "user@", ":", ":443", ":8443",
        "?", "#", "&", "=", "cb", "/cb", "/cb/", "notes", "/notes", "x", "a b", "%20", "%00", "%0d%0a", "\t", "\r", "\n",
        "\0", "\u202E", "[::1]", "%", "%zz",
    };

    [Fact]
    public void Whatever_the_candidate_the_landing_stays_in_the_application_or_on_an_allow_listed_origin()
    {
        var random = new Random(Seed);
        for (var round = 0; round < Rounds; round++)
        {
            var count = random.Next(1, 10);
            var candidate = string.Concat(Enumerable.Range(0, count).Select(_ => Pieces[random.Next(Pieces.Length)]));

            ReturnUrlPolicy.Resolution landing = default;
            var resolve = () => landing = ReturnUrlPolicy.Resolve(candidate, AllowList, Fallback, new PathString("/notes"));
            resolve.Should().NotThrow($"candidate {Show(candidate)}");

            if (landing.IsLocal)
            {
                landing.Url.Should().StartWith("/", $"candidate {Show(candidate)}");
                landing.Url.Should().NotStartWith("//", $"candidate {Show(candidate)}");
                landing.Url.Should().NotStartWith("/\\", $"candidate {Show(candidate)}");
                landing.Url.Should().NotContain("\\", $"candidate {Show(candidate)}");
                landing.Url.Should().MatchRegex("^[!-~]+$", $"a local landing is printable ASCII; candidate {Show(candidate)}");
                continue;
            }

            landing.Url.Should().MatchRegex("^[!-~]+$", $"a Location header is printable ASCII; candidate {Show(candidate)}");
            var uri = new Uri(landing.Url, UriKind.Absolute);
            uri.Scheme.Should().BeOneOf("http", "https");
            uri.UserInfo.Should().BeEmpty($"candidate {Show(candidate)}");
            var allowed = uri.Host switch
            {
                "app.example" => uri.Scheme == "https" && uri.Port == 443,
                "partner.example.com" => uri.Scheme == "https" && uri.Port == 443
                    && (uri.AbsolutePath == "/cb" || uri.AbsolutePath.StartsWith("/cb/", StringComparison.Ordinal)),
                _ => false,
            };
            allowed.Should().BeTrue($"{landing.Url} is not under an allow-listed origin; candidate {Show(candidate)}");
        }
    }

    private static string Show(string value) => value.Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t").Replace("\0", "\\0");
}
