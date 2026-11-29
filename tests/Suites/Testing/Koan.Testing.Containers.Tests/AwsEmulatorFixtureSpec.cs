using System.Globalization;
using System.Net.Security;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using AwesomeAssertions;
using Koan.Testing.Containers;

namespace Koan.Testing.Containers.Tests;

public sealed class AwsEmulatorFixtureSpec
{
    private const string CredentialsText =
        "[default]\r\naws_access_key_id = EMULATOR0123456789AB\r\naws_secret_access_key = 0123456789ABCDEF0123456789ABCDEF01234567\r\n";

    [Fact]
    public void Credentials_file_in_shared_format_is_parsed()
    {
        AwsEmulatorImage.TryParseCredentials(CredentialsText, out var accessKey, out var secretKey).Should().BeTrue();

        accessKey.Should().Be("EMULATOR0123456789AB");
        secretKey.Should().Be("0123456789ABCDEF0123456789ABCDEF01234567");
    }

    [Theory]
    [InlineData("")]
    [InlineData("[default]\naws_access_key_id = X\n")]
    [InlineData("aws_access_key_id = X\naws_secret_access_key = Y\n")]
    public void Credentials_without_a_complete_key_pair_are_rejected(string text)
        => AwsEmulatorImage.TryParseCredentials(text, out _, out _).Should().BeFalse();

    [Fact]
    public void Connection_string_round_trips_every_field()
    {
        var composed = AwsEmulatorImage.ComposeConnectionString(
            "https://127.0.0.1:54321", "EMULATOR0123456789AB", "SECRET", "us-east-1", @"C:\temp\ca.pem");

        composed.Should().Be(
            @"Endpoint=https://127.0.0.1:54321;AccessKey=EMULATOR0123456789AB;SecretKey=SECRET;Region=us-east-1;CaCertificatePath=C:\temp\ca.pem");
        AwsEmulatorImage.TryParseConnectionString(composed, out var parsed).Should().BeTrue();
        parsed.Should().Be(new AwsEmulatorConnection(
            "https://127.0.0.1:54321", "EMULATOR0123456789AB", "SECRET", "us-east-1", @"C:\temp\ca.pem"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Endpoint=https://127.0.0.1:1;AccessKey=A")]
    [InlineData("Endpoint=https://127.0.0.1:1;AccessKey=A;SecretKey=B;CaCertificatePath=ca.pem")]
    [InlineData("Endpoint=https://127.0.0.1:1;AccessKey=A;SecretKey=B;Region=us-east-1")]
    public void Incomplete_connection_string_is_rejected(string? text)
        => AwsEmulatorImage.TryParseConnectionString(text, out _).Should().BeFalse();

    [Fact]
    public void Dockerfile_selects_the_rpm_for_the_architecture()
    {
        var x64 = AwsEmulatorImage.Dockerfile(Architecture.X64);
        var arm = AwsEmulatorImage.Dockerfile(Architecture.Arm64);

        x64.Should().Contain("aws-emulator-x86_64.rpm").And.NotContain("aarch64");
        arm.Should().Contain("aws-emulator-aarch64.rpm").And.NotContain("x86_64");
        x64.Should().StartWith("FROM public.ecr.aws/amazonlinux/amazonlinux:2023-minimal")
            .And.Contain("USER 1000")
            .And.Contain("EMULATOR_BIND_ADDRESS=0.0.0.0")
            .And.Contain("ENTRYPOINT [\"aws-emulator\"]");
    }

    [Fact]
    public void Missing_connection_string_key_is_named_without_echoing_values()
    {
        AwsEmulatorImage.TryParseConnectionString(
            "Endpoint=https://127.0.0.1:1;AccessKey=A;SecretKey=B;Region=us-east-1", out _, out var missing).Should().BeFalse();

        missing.Should().Be(AwsEmulatorImage.CaCertificatePathKey);
    }

    [Theory]
    [InlineData(Architecture.X86)]
    [InlineData(Architecture.Arm)]
    [InlineData(Architecture.Wasm)]
    public void Unsupported_architecture_is_rejected_instead_of_given_the_wrong_rpm(Architecture architecture)
    {
        var build = () => AwsEmulatorImage.Dockerfile(architecture);

        build.Should().Throw<PlatformNotSupportedException>().WithMessage($"*{architecture}*");
    }

    [Fact]
    public void Container_files_live_under_the_emulator_port_directory()
        => AwsEmulatorImage.ContainerFile(AwsEmulatorImage.CaFileName)
            .Should().Be("/home/emulator/.aws/emulator/9297/ca.pem");

    [Fact]
    [Trait("KoanLane", "native")]
    public async Task Real_emulator_serves_https_trusted_by_its_ca_and_accepts_only_the_fixture_keys()
    {
        await using var fixture = new AwsEmulatorFixture();
        await fixture.InitializeAsync();
        var ct = TestContext.Current.CancellationToken;

        fixture.AccessKey.Should().MatchRegex("^EMULATOR[0-9A-F]{12}$");
        fixture.SecretKey.Should().MatchRegex("^[0-9A-F]{40}$");
        fixture.Region.Should().Be(AwsEmulatorImage.DefaultRegion);
        File.Exists(fixture.CaCertificatePath).Should().BeTrue();

        // Trust is real: a client that does not trust the per-run CA is rejected.
        using (var untrusted = new HttpClient())
        {
            var call = () => untrusted.GetAsync($"{fixture.EndpointUrl}/__admin/health", ct);
            await call.Should().ThrowAsync<HttpRequestException>();
        }

        using var client = new HttpClient(TrustingHandler(fixture.CaCertificatePath));

        using var health = await client.GetAsync($"{fixture.EndpointUrl}/__admin/health", ct);
        health.StatusCode.Should().Be(System.Net.HttpStatusCode.OK);
        (await health.Content.ReadAsStringAsync(ct)).Trim().Should().Be("ok");

        // The extracted key pair is valid: a SigV4-signed S3 ListBuckets succeeds with it and fails with a wrong key.
        using var good = await client.SendAsync(SignedListBuckets(fixture, fixture.AccessKey), ct);
        good.StatusCode.Should().Be(System.Net.HttpStatusCode.OK);

        using var bad = await client.SendAsync(SignedListBuckets(fixture, "EMULATOR000000000000"), ct);
        bad.StatusCode.Should().Be(System.Net.HttpStatusCode.Forbidden);
    }

    private static SocketsHttpHandler TrustingHandler(string caPath)
    {
        var root = X509CertificateLoader.LoadCertificateFromFile(caPath);
        return new SocketsHttpHandler
        {
            SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
                {
                    if (certificate is null) return false;
                    // Only the (expected) untrusted-root chain error may remain; a name mismatch must fail.
                    if ((errors & ~SslPolicyErrors.RemoteCertificateChainErrors) != SslPolicyErrors.None) return false;
                    using var chain = new X509Chain();
                    chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                    chain.ChainPolicy.CustomTrustStore.Add(root);
                    chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                    return chain.Build(new X509Certificate2(certificate));
                }
            }
        };
    }

    private static HttpRequestMessage SignedListBuckets(AwsEmulatorFixture fixture, string accessKey)
    {
        const string service = "s3";
        const string algorithm = "AWS4-HMAC-SHA256";
        const string signedHeaders = "host;x-amz-content-sha256;x-amz-date";
        var uri = new Uri(fixture.EndpointUrl + "/");
        var now = DateTime.UtcNow;
        var stamp = now.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var day = now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var payloadHash = Hex(SHA256.HashData(Array.Empty<byte>()));
        var scope = $"{day}/{fixture.Region}/{service}/aws4_request";

        var canonical = string.Join(
            '\n',
            "GET",
            "/",
            "",
            $"host:{uri.Authority}",
            $"x-amz-content-sha256:{payloadHash}",
            $"x-amz-date:{stamp}",
            "",
            signedHeaders,
            payloadHash);
        var toSign = string.Join(
            '\n',
            algorithm,
            stamp,
            scope,
            Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))));
        var key = Hmac(Encoding.UTF8.GetBytes("AWS4" + fixture.SecretKey), day);
        key = Hmac(key, fixture.Region);
        key = Hmac(key, service);
        key = Hmac(key, "aws4_request");
        var signature = Hex(Hmac(key, toSign));

        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.TryAddWithoutValidation("x-amz-date", stamp);
        request.Headers.TryAddWithoutValidation("x-amz-content-sha256", payloadHash);
        request.Headers.TryAddWithoutValidation(
            "Authorization",
            $"{algorithm} Credential={accessKey}/{scope}, SignedHeaders={signedHeaders}, Signature={signature}");
        return request;
    }

    private static byte[] Hmac(byte[] key, string data) => HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(data));

    private static string Hex(byte[] bytes) => Convert.ToHexStringLower(bytes);
}
