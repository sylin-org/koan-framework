using Koan.Storage.Connector.S3.Tests.Conformance;
using Koan.Storage.Connector.S3.Tests.Oracle;

namespace Koan.Storage.Connector.S3.Tests;

/// <summary>
/// The S3 provider's own contract against the in-process wire oracle, with the oracle's request journal as wire
/// evidence for bucket creation, presigning and refused credentials. What every store owes runs in
/// <see cref="S3OracleStorageConformance"/>.
/// </summary>
public sealed class S3OracleConformanceSpec : S3ProviderConformanceSpecs
{
    private S3WireOracle? _oracle;

    private S3WireOracle Wire => _oracle ?? throw new InvalidOperationException("The oracle has not started.");

    public override async ValueTask InitializeAsync()
    {
        _oracle = await S3WireOracle.Start(new S3WireOracleOptions());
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
