using System.Net;
using Koan.Storage.Connector.S3.Tests.Conformance;
using Koan.Testing.Containers;

namespace Koan.Storage.Connector.S3.AwsEmulator.Tests;

/// <summary>
/// Evidence that the second witness is the real AWS Emulator and not something that merely answers: it serves HTTPS
/// under its own per-run root, hands out keys in its documented shape, and refuses an unsigned request.
/// </summary>
public sealed class AwsEmulatorWitnessSpec(AwsEmulatorFixture fixture)
{
    [Fact]
    public async Task The_emulator_answers_its_health_check_over_TLS_trusted_only_through_its_own_root()
    {
        var endpoint = new Uri(fixture.EndpointUrl);
        endpoint.Scheme.Should().Be(Uri.UriSchemeHttps);
        endpoint.Host.Should().Be("127.0.0.1");
        fixture.AccessKey.Should().MatchRegex("^EMULATOR[0-9A-F]{12}$");
        fixture.SecretKey.Should().MatchRegex("^[0-9A-F]{40}$");

        using var http = new HttpClient(PrivateRootTrust.CreateHandler(fixture.CaCertificatePath));
        using var health = await http.GetAsync(new Uri(endpoint, "/__admin/health"));

        health.StatusCode.Should().Be(HttpStatusCode.OK);
        (await health.Content.ReadAsStringAsync()).Trim().Should().Be("ok");
    }

    [Fact]
    public async Task The_emulator_refuses_an_unsigned_request()
    {
        using var http = new HttpClient(PrivateRootTrust.CreateHandler(fixture.CaCertificatePath));

        using var response = await http.GetAsync(new Uri(new Uri(fixture.EndpointUrl), "/no-such-bucket-koan/key.txt"));

        // The guide: an unsigned request is refused with 403, or with 404 when the emulator cannot tell which
        // service it was meant for. Either way it must not be served.
        response.StatusCode.Should().BeOneOf(HttpStatusCode.Forbidden, HttpStatusCode.NotFound);
        (await response.Content.ReadAsStringAsync()).Should().NotContain("<ListBucketResult");
    }
}
