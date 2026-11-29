using Koan.Storage.Connector.S3.Tests.Oracle;

namespace Koan.Storage.Connector.S3.Tests;

/// <summary>
/// The oracle's verifier is only an oracle if it is right independently of the SDK it judges. These are the worked
/// examples AWS publishes for S3 Signature Version 4 ("Signature Calculations for the Authorization Header" and
/// "Authenticating Requests: Using Query Parameters"), with AWS's documented example credentials and signatures. A
/// verifier that accepted whatever Minio sends but deviated from the specification would fail here.
/// </summary>
public sealed class S3SigV4KnownAnswerSpec
{
    private const string AccessKey = "AKIAIOSFODNN7EXAMPLE";
    private const string SecretKey = "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY";
    private const string Host = "examplebucket.s3.amazonaws.com";
    private const string AmzDate = "20130524T000000Z";
    private const string Credential = AccessKey + "/20130524/us-east-1/s3/aws4_request";
    private static readonly DateTimeOffset SignedAt = new(2013, 5, 24, 0, 0, 0, TimeSpan.Zero);

    private static S3SignatureVerifier Verifier(DateTimeOffset now)
        => new(new Dictionary<string, string>(StringComparer.Ordinal) { [AccessKey] = SecretKey }, "us-east-1", () => now);

    private static Dictionary<string, string> Headers(params (string Name, string Value)[] headers)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in headers) map[name] = value;
        return map;
    }

    private static string Authorization(string signedHeaders, string signature)
        => $"AWS4-HMAC-SHA256 Credential={Credential},SignedHeaders={signedHeaders},Signature={signature}";

    [Fact]
    public void The_signing_key_chain_and_empty_payload_hash_match_the_specification()
    {
        S3SigV4.EmptyPayloadHash.Should().Be("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855");
        S3SigV4.Sha256Hex("Welcome to Amazon S3.").Should().Be("44ce7dd67c959e0d3524ffac1771dfbba87d2b6b4b4e99e42034a8b803f8b072");
        S3SigV4.UriEncode("test$file.text", encodeSlash: true).Should().Be("test%24file.text");
        S3SigV4.UriEncode("a b/c~d", encodeSlash: false).Should().Be("a%20b/c~d");
    }

    [Fact]
    public void AWS_GET_object_example_verifies()
    {
        var request = new S3SignedRequest("GET", "/test.txt", S3SigV4.ParseQuery(""), Headers(
            ("Host", Host),
            ("Range", "bytes=0-9"),
            ("x-amz-content-sha256", S3SigV4.EmptyPayloadHash),
            ("x-amz-date", AmzDate),
            ("Authorization", Authorization("host;range;x-amz-content-sha256;x-amz-date", "f0e8bdb87c964420e857bd35b5d6ed310bd44f0170aba48dd91039c6036bdb41"))),
            S3SigV4.EmptyPayloadHash);

        Verifier(SignedAt).Verify(request).Verdict.Should().Be(S3AuthVerdict.Verified);
    }

    [Fact]
    public void AWS_PUT_object_example_verifies_and_a_different_body_is_a_payload_mismatch()
    {
        var bodyHash = S3SigV4.Sha256Hex("Welcome to Amazon S3.");
        S3SignedRequest Request(string actualBodyHash) => new("PUT", "/test%24file.text", S3SigV4.ParseQuery(""), Headers(
            ("Host", Host),
            ("Date", "Fri, 24 May 2013 00:00:00 GMT"),
            ("x-amz-storage-class", "REDUCED_REDUNDANCY"),
            ("x-amz-content-sha256", bodyHash),
            ("x-amz-date", AmzDate),
            ("Authorization", Authorization("date;host;x-amz-content-sha256;x-amz-date;x-amz-storage-class", "98ad721746da40c64f1a55b78f14c238d841ea1380cd77a1b5971af0ece108bd"))),
            actualBodyHash);

        Verifier(SignedAt).Verify(Request(bodyHash)).Verdict.Should().Be(S3AuthVerdict.Verified);
        var tampered = Verifier(SignedAt).Verify(Request(S3SigV4.Sha256Hex("Welcome to Amazon S4.")));
        tampered.Verdict.Should().Be(S3AuthVerdict.PayloadHashMismatch);
        tampered.ErrorCode.Should().Be("XAmzContentSHA256Mismatch");
    }

    [Theory]
    [InlineData("lifecycle", "fea454ca298b7da1c68078a5d1bdbfbbe0d65c699e0f91ac7a200a0136783543")]
    [InlineData("max-keys=2&prefix=J", "34b48302e7b5fa45bde8084f4b7868a86f0a534bc59db6670ed5711ef69dc6f7")]
    public void AWS_bucket_examples_verify(string rawQuery, string signature)
    {
        var request = new S3SignedRequest("GET", "/", S3SigV4.ParseQuery(rawQuery), Headers(
            ("Host", Host),
            ("x-amz-content-sha256", S3SigV4.EmptyPayloadHash),
            ("x-amz-date", AmzDate),
            ("Authorization", Authorization("host;x-amz-content-sha256;x-amz-date", signature))),
            S3SigV4.EmptyPayloadHash);

        Verifier(SignedAt).Verify(request).Verdict.Should().Be(S3AuthVerdict.Verified);
    }

    [Theory]
    [InlineData(0, "aeeed9bbccd4d02ee5c0109b86d86835f995330da4c265957d157751f604d404", S3AuthVerdict.Verified)]
    [InlineData(86_401, "aeeed9bbccd4d02ee5c0109b86d86835f995330da4c265957d157751f604d404", S3AuthVerdict.Expired)]
    [InlineData(0, "aeeed9bbccd4d02ee5c0109b86d86835f995330da4c265957d157751f604d405", S3AuthVerdict.SignatureMismatch)]
    public void AWS_presigned_URL_example_verifies_expires_and_detects_tampering(int secondsLater, string signature, S3AuthVerdict expected)
    {
        var query = "X-Amz-Algorithm=AWS4-HMAC-SHA256"
                    + "&X-Amz-Credential=AKIAIOSFODNN7EXAMPLE%2F20130524%2Fus-east-1%2Fs3%2Faws4_request"
                    + "&X-Amz-Date=20130524T000000Z&X-Amz-Expires=86400&X-Amz-SignedHeaders=host"
                    + "&X-Amz-Signature=" + signature;
        var request = new S3SignedRequest("GET", "/test.txt", S3SigV4.ParseQuery(query), Headers(("Host", Host)), S3SigV4.EmptyPayloadHash);

        var result = Verifier(SignedAt.AddSeconds(secondsLater)).Verify(request);

        result.Mode.Should().Be(S3AuthMode.Presigned);
        result.Verdict.Should().Be(expected);
    }

    [Fact]
    public void An_unsigned_amz_header_on_the_AWS_presigned_URL_example_is_refused()
    {
        // Verifier policy (moved here from the provider wire spec, where it tested the oracle, not the provider).
        var query = "X-Amz-Algorithm=AWS4-HMAC-SHA256"
                    + "&X-Amz-Credential=AKIAIOSFODNN7EXAMPLE%2F20130524%2Fus-east-1%2Fs3%2Faws4_request"
                    + "&X-Amz-Date=20130524T000000Z&X-Amz-Expires=86400&X-Amz-SignedHeaders=host"
                    + "&X-Amz-Signature=aeeed9bbccd4d02ee5c0109b86d86835f995330da4c265957d157751f604d404";
        var request = new S3SignedRequest("GET", "/test.txt", S3SigV4.ParseQuery(query),
            Headers(("Host", Host), ("x-amz-request-payer", "requester")), S3SigV4.EmptyPayloadHash);

        var result = Verifier(SignedAt).Verify(request);

        result.Mode.Should().Be(S3AuthMode.Presigned);
        result.Verdict.Should().Be(S3AuthVerdict.UnsignedAmzHeader);
    }

    [Fact]
    public void A_wrong_secret_an_unknown_key_and_a_stale_clock_are_each_refused_for_their_own_reason()
    {
        var headers = Headers(
            ("Host", Host),
            ("Range", "bytes=0-9"),
            ("x-amz-content-sha256", S3SigV4.EmptyPayloadHash),
            ("x-amz-date", AmzDate),
            ("Authorization", Authorization("host;range;x-amz-content-sha256;x-amz-date", "f0e8bdb87c964420e857bd35b5d6ed310bd44f0170aba48dd91039c6036bdb41")));
        var request = new S3SignedRequest("GET", "/test.txt", S3SigV4.ParseQuery(""), headers, S3SigV4.EmptyPayloadHash);

        var wrongSecret = new S3SignatureVerifier(
            new Dictionary<string, string>(StringComparer.Ordinal) { [AccessKey] = SecretKey + "x" }, "us-east-1", () => SignedAt);
        wrongSecret.Verify(request).ErrorCode.Should().Be("SignatureDoesNotMatch");

        var unknownKey = new S3SignatureVerifier(
            new Dictionary<string, string>(StringComparer.Ordinal) { ["SOMEONEELSE"] = SecretKey }, "us-east-1", () => SignedAt);
        unknownKey.Verify(request).Verdict.Should().Be(S3AuthVerdict.UnknownAccessKey);

        Verifier(SignedAt.AddMinutes(16)).Verify(request).Verdict.Should().Be(S3AuthVerdict.RequestTimeTooSkewed);

        var otherRegion = new S3SignatureVerifier(
            new Dictionary<string, string>(StringComparer.Ordinal) { [AccessKey] = SecretKey }, "eu-west-1", () => SignedAt);
        otherRegion.Verify(request).Verdict.Should().Be(S3AuthVerdict.WrongRegion);

        headers["x-amz-meta-unsigned"] = "smuggled";
        Verifier(SignedAt).Verify(request).Verdict.Should().Be(S3AuthVerdict.UnsignedAmzHeader);
    }

    [Fact]
    public void An_aws_chunked_payload_is_refused_loudly_rather_than_accepted_unchecked()
    {
        var request = new S3SignedRequest("PUT", "/test.txt", S3SigV4.ParseQuery(""), Headers(
            ("Host", Host),
            ("x-amz-content-sha256", "STREAMING-AWS4-HMAC-SHA256-PAYLOAD"),
            ("x-amz-date", AmzDate),
            ("Authorization", Authorization("host;x-amz-content-sha256;x-amz-date", new string('0', 64)))),
            S3SigV4.EmptyPayloadHash);

        Verifier(SignedAt).Verify(request).Verdict.Should().Be(S3AuthVerdict.StreamingPayloadUnsupported);
    }
}
