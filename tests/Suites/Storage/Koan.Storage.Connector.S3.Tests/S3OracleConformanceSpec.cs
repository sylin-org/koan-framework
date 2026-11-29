using Koan.Storage.Connector.S3.Tests.Conformance;
using Koan.Storage.Connector.S3.Tests.Oracle;

namespace Koan.Storage.Connector.S3.Tests;

/// <summary>
/// The shared S3 conformance contract against the in-process wire oracle, with the oracle's request journal as
/// wire evidence: every hook below asserts HOW a behavior crossed the wire, so a provider that got the right answer
/// the wrong way (a GET+PUT "copy", a whole-object "range", a single unpaged listing) still fails.
/// A page holds at most three keys, so any listing beyond three objects has to follow continuation tokens.
/// </summary>
public sealed class S3OracleConformanceSpec : S3ProviderConformanceSpecs
{
    private const int PageSize = 3;
    private S3WireOracle? _oracle;

    private S3WireOracle Wire => _oracle ?? throw new InvalidOperationException("The oracle has not started.");

    public override async ValueTask InitializeAsync()
    {
        _oracle = await S3WireOracle.Start(new S3WireOracleOptions { MaxKeysPerPage = PageSize });
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        if (_oracle is not null) await _oracle.DisposeAsync();
    }

    protected override S3StorageOptions BackendOptions() => new()
    {
        Endpoint = Wire.EndpointUrl,
        AccessKey = Wire.AccessKey,
        SecretKey = Wire.SecretKey,
        Region = Wire.Region,
        UseSsl = false,
    };

    protected override HttpClient CreateBareHttpClient() => new();

    protected override Task MoveClockPast(TimeSpan expiry)
    {
        var shift = expiry + TimeSpan.FromSeconds(5);
        Wire.Clock = () => DateTimeOffset.UtcNow + shift;
        return Task.CompletedTask;
    }

    protected override int? WireRequestCount => Wire.Journal.Count;

    protected override void ThenUploadsWereSignedAndStored(string bucket, string key, byte[] expected)
    {
        var writes = Wire.Journal
            .Where(entry => entry.Bucket == bucket && entry.Key == key && entry.Operation is S3Operation.PutObject
                or S3Operation.InitiateMultipartUpload or S3Operation.UploadPart or S3Operation.CompleteMultipartUpload)
            .ToList();
        writes.Should().NotBeEmpty();
        writes.Should().OnlyContain(entry => entry.Verified && entry.AuthMode == S3AuthMode.Header && entry.Status == 200,
            "every upload request is SigV4-verified, payload hash included");
        Wire.Store.TryGet(bucket, key, out var stored).Should().BeTrue();
        System.Security.Cryptography.SHA256.HashData(stored.Data).Should().Equal(System.Security.Cryptography.SHA256.HashData(expected));
        Wire.Store.OpenUploadCount.Should().Be(0, "no multipart upload may be left open");
    }

    protected override void ThenRangeWasServedPartially(string bucket, string key, long first, long last)
    {
        var gets = Wire.JournalOf(S3Operation.GetObject).Where(entry => entry.Bucket == bucket && entry.Key == key).ToList();
        gets.Should().NotBeEmpty();
        gets.Should().OnlyContain(entry => entry.Range != null, "a range read never downloads the whole object");
        var served = gets[^1];
        served.Status.Should().Be(206);
        served.Verified.Should().BeTrue();
        S3ByteRange.Resolve(served.Range, RangePayload.Length, out var range).Should().Be(S3ByteRange.Outcome.Partial);
        range.First.Should().Be(first);
        range.Last.Should().Be(last);
    }

    protected override void ThenListingFollowedContinuation(string bucket, string prefix)
    {
        var pages = Wire.JournalOf(S3Operation.ListObjectsV2)
            .Where(entry => entry.Bucket == bucket
                            && S3SigV4.ParseQuery(entry.RawQuery).Any(parameter => parameter.Key == "prefix" && parameter.Value == prefix))
            .ToList();

        // Eight keys under the prefix (seven items and the marker), three per page: three pages, two continuations.
        pages.Should().HaveCount(3);
        pages.Count(page => page.HasQueryParameter("continuation-token")).Should().Be(2);
        pages.Should().OnlyContain(page => page.Verified && page.Status == 200);
    }

    protected override void ThenCopyWasOneServerSideRequest(string sourceBucket, string sourceKey, string targetBucket, string targetKey)
    {
        var copy = Wire.JournalOf(S3Operation.CopyObject).Where(entry => entry.Bucket == targetBucket && entry.Key == targetKey).ToList();
        copy.Should().ContainSingle();
        Uri.UnescapeDataString(copy[0].CopySource!).TrimStart('/').Should().Be($"{sourceBucket}/{sourceKey}");
        copy[0].Verified.Should().BeTrue("x-amz-copy-source is an x-amz header, so it must be signed");
        copy[0].Status.Should().Be(200);
        Wire.JournalOf(S3Operation.GetObject).Should().NotContain(entry => entry.Bucket == sourceBucket && entry.Key == sourceKey,
            "a server-side copy never downloads the source");
        Wire.JournalOf(S3Operation.PutObject).Should().NotContain(entry => entry.Bucket == targetBucket && entry.Key == targetKey,
            "a server-side copy never uploads the target");
    }

    protected override void ThenBucketWasNeverCreated(string bucket)
    {
        Wire.Store.BucketExists(bucket).Should().BeFalse();
        Wire.JournalOf(S3Operation.CreateBucket).Should().NotContain(entry => entry.Bucket == bucket);
    }

    protected override void ThenBucketWasCreatedOnce(string bucket)
        => Wire.JournalOf(S3Operation.CreateBucket).Count(entry => entry.Bucket == bucket && entry.Status == 200).Should().Be(1);

    protected override void ThenPresignedRequestsWereRefused(string bucket, string key, bool expired)
    {
        var expectedVerdict = expired ? S3AuthVerdict.Expired : S3AuthVerdict.SignatureMismatch;
        Wire.Journal.Should().Contain(entry => entry.Bucket == bucket && entry.Key == key
                                                 && entry.AuthMode == S3AuthMode.Presigned
                                                 && entry.Verdict == expectedVerdict
                                                 && entry.Status == 403);
        if (!expired)
        {
            Wire.Journal.Should().Contain(entry => entry.AuthMode == S3AuthMode.Presigned && entry.Verdict == S3AuthVerdict.Verified,
                "the untampered URL was accepted by recomputing its signature, not by ignoring it");
        }
    }

    protected override void ThenWrongCredentialsWereRefusedBySignature(bool wrongAccessKey)
    {
        var expected = wrongAccessKey ? S3AuthVerdict.UnknownAccessKey : S3AuthVerdict.SignatureMismatch;
        Wire.Journal.Should().Contain(entry => entry.Verdict == expected && entry.Status == 403);
        Wire.Journal.Should().NotContain(entry => entry.Key == "intrusion.txt" && entry.Verified);
        Wire.Store.TryGet(Bucket(Docs), "intrusion.txt", out _).Should().BeFalse();
    }
}
