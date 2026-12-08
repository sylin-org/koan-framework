using System.Net;
using Koan.Storage.Connector.S3.Tests.Oracle;

namespace Koan.Storage.Connector.S3.Tests;

/// <summary>
/// The oracle is proven by what it refuses. If it answered an anonymous request, accepted a bucket in the host
/// name, or misread a range, every conformance spec judged by it would be worthless; these specs make sure it can
/// say no, and says it the way S3 does.
/// </summary>
public sealed class S3WireOracleSelfSpec : IAsyncLifetime
{
    private S3WireOracle? _oracle;

    private S3WireOracle Wire => _oracle ?? throw new InvalidOperationException("The oracle has not started.");

    // T4: open the test's host flow in the constructor, so the host InitializeAsync builds joins it.
    private readonly IDisposable _hostFlow = Koan.Core.Hosting.App.AppHost.OpenFlow();

    public async ValueTask InitializeAsync() => _oracle = await S3WireOracle.Start();

    public async ValueTask DisposeAsync()
    {
        if (_oracle is not null) await _oracle.DisposeAsync();
    }

    [Fact]
    public async Task An_anonymous_request_is_refused_with_an_S3_AccessDenied_document()
    {
        Wire.Store.CreateBucket("public-bucket");
        using var http = new HttpClient();

        using var response = await http.GetAsync(new Uri(Wire.Endpoint, "/public-bucket/anything.txt"));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/xml");
        var body = await response.Content.ReadAsStringAsync();
        body.Should().StartWith("<?xml").And.Contain("<Code>AccessDenied</Code>").And.Contain("<RequestId>");
        var entry = Wire.Journal.Single();
        entry.AuthMode.Should().Be(S3AuthMode.Anonymous);
        entry.Verdict.Should().Be(S3AuthVerdict.Anonymous);
        entry.Operation.Should().Be(S3Operation.GetObject);
        entry.ErrorCode.Should().Be("AccessDenied");
    }

    [Fact]
    public async Task A_bucket_in_the_host_name_is_refused_as_the_emulator_refuses_virtual_hosted_style()
    {
        Wire.Store.CreateBucket("hosted");
        using var http = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Put, new Uri(Wire.Endpoint, "/key.txt"))
        {
            Content = new ByteArrayContent([1, 2, 3]),
        };
        request.Headers.Host = $"hosted.localhost:{Wire.Port}";

        using var response = await http.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        Wire.Journal.Single().Operation.Should().Be(S3Operation.VirtualHostRejected);
        Wire.Store.Keys("hosted").Should().BeEmpty();
    }

    [Fact]
    public async Task A_HEAD_refusal_carries_no_body_as_S3_sends_none()
    {
        using var http = new HttpClient();

        using var response = await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, new Uri(Wire.Endpoint, "/nothing/here")));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await response.Content.ReadAsByteArrayAsync()).Should().BeEmpty();
    }

    [Theory]
    [InlineData("bytes=0-0", 20L, S3ByteRange.Outcome.Partial, 0L, 0L)]
    [InlineData("bytes=5-9", 20L, S3ByteRange.Outcome.Partial, 5L, 9L)]
    [InlineData("bytes=15-1000", 20L, S3ByteRange.Outcome.Partial, 15L, 19L)]
    [InlineData("bytes=10-", 20L, S3ByteRange.Outcome.Partial, 10L, 19L)]
    [InlineData("bytes=-3", 20L, S3ByteRange.Outcome.Partial, 17L, 19L)]
    [InlineData("bytes=20-", 20L, S3ByteRange.Outcome.Unsatisfiable, 0L, 0L)]
    [InlineData("bytes=0-", 0L, S3ByteRange.Outcome.Unsatisfiable, 0L, 0L)]
    [InlineData("bytes=9-5", 20L, S3ByteRange.Outcome.Whole, 0L, 0L)]
    [InlineData("bytes=0-1,4-5", 20L, S3ByteRange.Outcome.Whole, 0L, 0L)]
    [InlineData(null, 20L, S3ByteRange.Outcome.Whole, 0L, 0L)]
    public void Range_headers_resolve_as_S3_honours_them(string? header, long length, S3ByteRange.Outcome outcome, long first, long last)
    {
        S3ByteRange.Resolve(header, length, out var range).Should().Be(outcome);
        if (outcome != S3ByteRange.Outcome.Partial) return;
        range.First.Should().Be(first);
        range.Last.Should().Be(last);
        range.ContentRange(length).Should().Be($"bytes {first}-{last}/{length}");
    }
}
