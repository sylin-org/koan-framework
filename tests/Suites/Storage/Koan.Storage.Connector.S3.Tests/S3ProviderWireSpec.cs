using System.Net;
using System.Net.Sockets;
using System.Text;
using Koan.Storage.Abstractions;
using Koan.Storage.Abstractions.Capabilities;
using Koan.Storage.Connector.S3.Tests.Conformance;
using Koan.Storage.Connector.S3.Tests.Oracle;

namespace Koan.Storage.Connector.S3.Tests;

/// <summary>
/// Provider facts only a wire witness can establish: that every request was actually Signature-V4 verified with a
/// real payload hash, which way the endpoint picks TLS, that presigning needs no network at all, that the region is
/// part of the signature, that an unprefixed container is its own bucket, and the declared capability set.
/// </summary>
public sealed class S3ProviderWireSpec : IAsyncLifetime
{
    private readonly List<S3StorageProvider> _providers = [];
    private S3WireOracle? _oracle;

    private S3WireOracle Wire => _oracle ?? throw new InvalidOperationException("The oracle has not started.");

    public async ValueTask InitializeAsync() => _oracle = await S3WireOracle.Start();

    public async ValueTask DisposeAsync()
    {
        foreach (var provider in _providers) provider.Dispose();
        if (_oracle is not null) await _oracle.DisposeAsync();
    }

    private S3StorageProvider Provider(Action<S3StorageOptions>? configure = null)
    {
        var options = new S3StorageOptions
        {
            Endpoint = Wire.EndpointUrl,
            AccessKey = Wire.AccessKey,
            SecretKey = Wire.SecretKey,
            Region = Wire.Region,
            BucketPrefix = "wire",
            AutoCreateBuckets = true,
            DiscoverEmulator = false,
        };
        configure?.Invoke(options);
        var provider = new S3StorageProvider(Microsoft.Extensions.Options.Options.Create(options));
        _providers.Add(provider);
        return provider;
    }

    [Fact]
    public void The_provider_declares_exactly_the_capabilities_it_performs()
    {
        var provider = Provider();

        provider.Name.Should().Be("s3");
        provider.Placement.Should().Be(StorageProviderPlacement.Remote);
        StorageCaps.Describe(provider).All.Select(static capability => capability.Id).Should().BeEquivalentTo(
        [
            StorageCaps.SequentialRead.Id,
            StorageCaps.Seek.Id,
            StorageCaps.PresignedRead.Id,
            StorageCaps.PresignedWrite.Id,
            StorageCaps.ServerSideCopy.Id,
            StorageCaps.Stat.Id,
            StorageCaps.List.Id,
        ]);
    }

    [Fact]
    public async Task Every_request_of_a_full_lifecycle_is_header_signed_with_the_real_payload_hash()
    {
        var provider = Provider();
        var payload = Encoding.UTF8.GetBytes("lifecycle");

        await provider.Write("life", "a.txt", new MemoryStream(payload), "text/plain");
        await provider.Head("life", "a.txt");
        (await S3ProviderTestIo.ReadAll(await provider.OpenRead("life", "a.txt"))).Should().Equal(payload);
        await provider.Copy("life", "a.txt", "life", "b.txt");
        await foreach (var _ in provider.ListObjects("life", null)) { }
        (await provider.Delete("life", "b.txt")).Should().BeTrue();

        var journal = Wire.Journal;
        journal.Should().NotBeEmpty();
        journal.Should().OnlyContain(entry => entry.Verified && entry.AuthMode == S3AuthMode.Header);
        journal.Should().NotContain(entry => entry.Operation == S3Operation.Unsupported || entry.Operation == S3Operation.ListObjectsV1);
        var put = journal.Single(entry => entry.Operation == S3Operation.PutObject && entry.Key == "a.txt");
        put.ContentSha256.Should().Be(S3SigV4.Sha256Hex(payload), "over plain HTTP the SDK signs the body hash, and the oracle checked it");
        journal.Should().Contain(entry => entry.Operation == S3Operation.DeleteObject && entry.Key == "b.txt" && entry.Status == 204);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_scheme_in_Endpoint_decides_TLS_over_UseSsl_and_a_bare_host_port_keeps_UseSsl(bool urlForm)
    {
        var provider = Provider(options =>
        {
            // http:// with UseSsl=true must still speak plain HTTP; bare host:port with UseSsl=false likewise.
            options.Endpoint = urlForm ? Wire.EndpointUrl : $"127.0.0.1:{Wire.Port}";
            options.UseSsl = urlForm;
        });

        await provider.Write("scheme", "x.txt", new MemoryStream([1]), "text/plain");

        (await provider.Exists("scheme", "x.txt")).Should().BeTrue();
    }

    [Fact]
    public async Task Presigning_needs_no_network_even_when_nothing_listens_at_the_endpoint()
    {
        var deadPort = FreePort();
        var provider = Provider(options => options.Endpoint = $"http://127.0.0.1:{deadPort}");

        var read = await provider.PresignRead("anything", "k.txt", TimeSpan.FromMinutes(1));
        var write = await provider.PresignWrite("anything", "k.txt", TimeSpan.FromMinutes(1), "text/plain");

        read.Port.Should().Be(deadPort);
        write.Port.Should().Be(deadPort);
        read.Query.Should().Contain("X-Amz-Signature=");
        write.Query.Should().Contain("X-Amz-Signature=");
    }

    [Fact]
    public async Task The_region_is_part_of_the_signature()
    {
        var provider = Provider(options => options.Region = "eu-west-1");

        var act = () => provider.Write("region", "x.txt", new MemoryStream([1]), "text/plain");

        await act.Should().ThrowAsync<Exception>();
        Wire.Journal.Should().Contain(entry => entry.Verdict == S3AuthVerdict.WrongRegion);
        Wire.Store.BucketNames().Should().BeEmpty();
    }

    [Fact]
    public async Task Without_a_BucketPrefix_the_bucket_is_namespaced_by_a_named_application_and_bare_otherwise()
    {
        var provider = Provider(options => options.BucketPrefix = null);

        await provider.Write("plain-container", "x.txt", new MemoryStream([3]), "text/plain");

        // STOR-0009: an application that named itself namespaces its buckets; the unnamed default does not.
        var appCode = Koan.Core.Hosting.App.AppHost.Identity.Code;
        var expected = string.IsNullOrWhiteSpace(appCode) || appCode == "koan-app"
            ? "plain-container"
            : $"{appCode}-plain-container";
        Wire.Store.BucketNames().Should().Equal(expected);
    }

    [Fact]
    public async Task A_presigned_URL_is_query_signed_and_verified_by_the_oracle()
    {
        // The oracle's own refusal of an unsigned x-amz-* header on a presigned URL is verifier policy, not provider
        // behavior, and is pinned in S3SigV4KnownAnswerSpec.
        var provider = Provider();
        await provider.Write("presign", "doc.txt", new MemoryStream([8, 8]), "text/plain");
        var url = await provider.PresignRead("presign", "doc.txt", TimeSpan.FromMinutes(2));

        using var http = new HttpClient();
        using (var ok = await http.GetAsync(url))
        {
            ok.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        Wire.Journal[^1].AuthMode.Should().Be(S3AuthMode.Presigned);
        Wire.Journal[^1].Verdict.Should().Be(S3AuthVerdict.Verified);
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try { return ((IPEndPoint)listener.LocalEndpoint).Port; }
        finally { listener.Stop(); }
    }
}
