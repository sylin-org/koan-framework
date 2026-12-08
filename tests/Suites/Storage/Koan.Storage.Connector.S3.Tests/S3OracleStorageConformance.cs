using Koan.Storage.Keys;
using Koan.Storage.Abstractions;
using Koan.Storage.Connector.S3.Infrastructure;
using Koan.Storage.Connector.S3.Tests.Oracle;
using Koan.Storage.TestKit;
using Koan.Data.Core;
using Koan.Testing;
using Koan.Testing.Integration;
using Microsoft.Extensions.Time.Testing;

namespace Koan.Storage.Connector.S3.Tests;

/// <summary>
/// The storage kit on S3 against the in-process wire oracle, with the oracle's request journal as wire evidence:
/// every hook asserts HOW a behaviour crossed the wire, so a store that got the right answer the wrong way (a GET+PUT
/// "copy", a whole-object "range", a single unpaged listing) still fails. A page holds at most three keys, so any
/// listing beyond three objects has to follow continuation tokens.
/// </summary>
public sealed class S3OracleStorageConformance : StorageProviderConformance
{
    private const int PageSize = 3;
    private S3WireOracle? _oracle;

    private S3WireOracle Wire => _oracle ?? throw new InvalidOperationException("The oracle has not started.");

    protected override string Store => S3StorageConstants.ProviderName;

    // T4: open the test's host flow in the constructor, so the host InitializeAsync builds joins it.
    private readonly IDisposable _hostFlow = Koan.Core.Hosting.App.AppHost.OpenFlow();

    public override async ValueTask InitializeAsync()
    {
        _oracle = await S3WireOracle.Start(new S3WireOracleOptions { MaxKeysPerPage = PageSize });
        await base.InitializeAsync();
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        if (_oracle is not null) await _oracle.DisposeAsync();
    }

    protected override void Configure(KoanIntegrationHost.Builder host)
    {
        var s3 = S3StorageConstants.Configuration.Section;
        host.WithSetting("Koan:Data:Sources:Default:Adapter", "inmemory")
            .WithSetting($"{s3}:{nameof(S3StorageOptions.Endpoint)}", Wire.EndpointUrl)
            .WithSetting($"{s3}:{nameof(S3StorageOptions.AccessKey)}", Wire.AccessKey)
            .WithSetting($"{s3}:{nameof(S3StorageOptions.SecretKey)}", Wire.SecretKey)
            .WithSetting($"{s3}:{nameof(S3StorageOptions.Region)}", Wire.Region)
            .WithSetting($"{s3}:{nameof(S3StorageOptions.BucketPrefix)}", Prefix)
            .WithSetting($"{s3}:{nameof(S3StorageOptions.DiscoverEmulator)}", "false");
    }

    protected override void Point(KoanIntegrationHost.Builder host, int port, string credential)
    {
        var s3 = S3StorageConstants.Configuration.Section;
        host.WithSetting("Koan:Data:Sources:Default:Adapter", "inmemory")
            .WithSetting($"{s3}:{nameof(S3StorageOptions.Endpoint)}", $"http://127.0.0.1:{port}")
            .WithSetting($"{s3}:{nameof(S3StorageOptions.AccessKey)}", "kit")
            .WithSetting($"{s3}:{nameof(S3StorageOptions.SecretKey)}", credential)
            .WithSetting($"{s3}:{nameof(S3StorageOptions.BucketPrefix)}", Prefix)
            .WithSetting($"{s3}:{nameof(S3StorageOptions.DiscoverEmulator)}", "false");
    }

    private string Bucket(string container) => $"{Prefix}-{container}";

    // S3 states no content type in a listing. The container's first listing starts the catalogue's rebuild, which asks
    // Head once per object (the accepted cost of a store without a typed listing); once the container is current the
    // catalogue answers, so a caller that stops after one item asks the store nothing more.
    [Fact]
    public async Task The_rebuild_heads_each_object_exactly_once_and_a_current_container_is_listed_without_Head()
    {
        const int Objects = 30;
        for (var index = 0; index < Objects; index++)
            await Put("lazy", $"item-{index:D2}.txt", new MemoryStream([(byte)index]), "text/plain");
        var before = Wire.JournalOf(S3Operation.HeadObject).Count;

        // A fast listing asks no Head of its own: every Head that follows is the rebuild's.
        IAsyncEnumerable<StorageObjectInfo> fast;
        using (StorageScope.HostScoped()) fast = Storage.ListObjects(Profile, "lazy", listing: StorageListing.Fast);
        (await fast.ToListAsync(TestContext.Current.CancellationToken)).Should().HaveCount(Objects);
        await Current("lazy");

        var heads = Wire.JournalOf(S3Operation.HeadObject).Skip(before).ToList();
        heads.Should().HaveCount(Objects);
        heads.Select(static entry => entry.Key).Should().OnlyHaveUniqueItems("the rebuild heads each object once");

        var after = Wire.JournalOf(S3Operation.HeadObject).Count;
        StorageObjectInfo? first = null;
        IAsyncEnumerable<StorageObjectInfo> listing;
        using (StorageScope.HostScoped()) listing = Storage.ListObjects(Profile, "lazy");
        await foreach (var item in listing)
        {
            first = item;
            break;
        }

        first!.ContentType.Should().Be("text/plain");
        Wire.JournalOf(S3Operation.HeadObject).Count.Should().Be(after, "a current container is answered by the catalogue");
    }

    // Until the container's rebuild has completed. The rebuild is not on a clock; the helper bounds the wait.
    private async Task Current(string container)
    {
        var store = Elected(Host.Services);
        var id = Catalogue.StoredContainer.IdOf(store.Node.Id, store.Names.Container(container).Value);
        using var scope = Host.Enter();
        await new FakeTimeProvider().AdvanceUntil(
            async () => (await Catalogue.StoredContainer.Get(id, TestContext.Current.CancellationToken))?.State == Catalogue.StoredContainerState.Current,
            TimeSpan.FromMilliseconds(100),
            TimeSpan.FromMinutes(10),
            TestContext.Current.CancellationToken);
    }

    protected override void ThenWriteWasStored(string container, string key, byte[] expected)
    {
        var bucket = Bucket(container);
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

    // A single-part, unencrypted S3 object's entity tag is the MD5 of its bytes.
    protected override void ThenETagDescribes(byte[] payload, string etag)
        => etag.Trim('"').Should().Be(Convert.ToHexStringLower(System.Security.Cryptography.MD5.HashData(payload)));

    protected override void ThenRangeWasServedPartially(string container, string key, long first, long last)
    {
        var gets = Wire.JournalOf(S3Operation.GetObject).Where(entry => entry.Bucket == Bucket(container) && entry.Key == key).ToList();
        gets.Should().NotBeEmpty();
        gets.Should().OnlyContain(entry => entry.Range != null, "a range read never downloads the whole object");
        var served = gets[^1];
        served.Status.Should().Be(206);
        served.Verified.Should().BeTrue();
        S3ByteRange.Resolve(served.Range, RangePayload.Length, out var range).Should().Be(S3ByteRange.Outcome.Partial);
        range.First.Should().Be(first);
        range.Last.Should().Be(last);
    }

    protected override void ThenListingFollowedContinuation(string container, string prefix)
    {
        var pages = Wire.JournalOf(S3Operation.ListObjectsV2)
            .Where(entry => entry.Bucket == Bucket(container)
                            && S3SigV4.ParseQuery(entry.RawQuery).Any(parameter => parameter.Key == "prefix" && parameter.Value == prefix))
            .ToList();

        // Seven keys under the prefix, three per page: three pages, two continuations.
        pages.Should().HaveCount(3);
        pages.Count(page => page.HasQueryParameter("continuation-token")).Should().Be(2);
        pages.Should().OnlyContain(page => page.Verified && page.Status == 200);
    }

    protected override void ThenCopyWasOneServerSideRequest(string sourceContainer, string targetContainer, string key)
    {
        var sourceBucket = Bucket(sourceContainer);
        var targetBucket = Bucket(targetContainer);
        var copy = Wire.JournalOf(S3Operation.CopyObject).Where(entry => entry.Bucket == targetBucket && entry.Key == key).ToList();
        copy.Should().ContainSingle();
        Uri.UnescapeDataString(copy[0].CopySource!).TrimStart('/').Should().Be($"{sourceBucket}/{key}");
        copy[0].Verified.Should().BeTrue("x-amz-copy-source is an x-amz header, so it must be signed");
        copy[0].Status.Should().Be(200);
        Wire.JournalOf(S3Operation.GetObject).Should().NotContain(entry => entry.Bucket == sourceBucket && entry.Key == key,
            "a server-side copy never downloads the source");
        Wire.JournalOf(S3Operation.PutObject).Should().NotContain(entry => entry.Bucket == targetBucket && entry.Key == key,
            "a server-side copy never uploads the target");
    }
}
