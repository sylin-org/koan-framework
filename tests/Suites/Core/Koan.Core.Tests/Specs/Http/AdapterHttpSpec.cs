using System.Net;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Http;
using Koan.Core.Nodes;
using Koan.Core.Security;
using Microsoft.Extensions.Configuration;

namespace Koan.Tests.Core.Unit.Specs.Http;

/// <summary>
/// What <see cref="AdapterHttp"/> guarantees around a call: the credential goes only to the bound route's origin, a
/// failed response reaches the family as a bounded capture with every secret removed (or none, when the call says
/// so), the timeout is always present, and a user-directed endpoint never reaches a non-public address.
/// </summary>
public sealed class AdapterHttpSpec
{
    private const string Key = "plain-fake-credential-7781";
    private const string Header = "x-api-key";
    private const string Tenant = "tenant-fake-0042";
    private const string QueryKey = "sig-fake-5519";
    private static readonly Uri Route = new("https://api.example.test/v1/");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static HttpProfile Profile => new()
    {
        Timeout = TimeSpan.FromMinutes(5),
        Retry = RetrySchedule.None,
        CredentialHeader = Header,
        SecretHeaders = ["x-tenant"],
        SecretQueryKeys = ["sig"]
    };

    [Fact]
    public async Task The_credential_is_sent_to_the_route_origin_and_nowhere_else()
    {
        var clock = FakeClock.Start();
        var script = new HttpScript(clock, HttpScript.Answer(200), HttpScript.Answer(200), HttpScript.Answer(200));
        using var http = AdapterHttp.Create(Profile, Route, new Secret(Key), clock, script);

        (await http.Send(new HttpRequestMessage(HttpMethod.Get, "models"), ct: Ct)).Dispose();
        (await http.At(new Uri("https://api.example.test/v2/")).Send(new HttpRequestMessage(HttpMethod.Get, "models"), ct: Ct)).Dispose();
        (await http.Send(new HttpRequestMessage(HttpMethod.Get, "https://cdn.example.test/image.png"), ct: Ct)).Dispose();

        script.Sends[0].Headers.Should().Contain(Header, Key);
        script.Sends[0].Uri.Should().Be(new Uri("https://api.example.test/v1/models"));
        script.Sends[1].Headers.Should().Contain(Header, Key);
        script.Sends[1].Uri.Should().Be(new Uri("https://api.example.test/v2/models"));
        script.Sends[2].Headers.Should().NotContainKey(Header, "another origin never receives the credential");
        http.HasCredential.Should().BeTrue();
    }

    [Fact]
    public async Task The_profile_headers_go_with_every_request_to_the_route_origin_and_a_request_keeps_its_own()
    {
        var clock = FakeClock.Start();
        var script = new HttpScript(clock, HttpScript.Answer(200), HttpScript.Answer(200), HttpScript.Answer(200), HttpScript.Answer(200));
        using var http = AdapterHttp.Create(Profile with { Headers = new Dictionary<string, string> { ["vendor-version"] = "2023-06-01" } }, Route, new Secret(Key), clock, script);
        using var component = new HttpClient(http.Handler(), disposeHandler: true);
        var own = new HttpRequestMessage(HttpMethod.Get, "models");
        own.Headers.TryAddWithoutValidation("vendor-version", "beta");

        (await http.Send(new HttpRequestMessage(HttpMethod.Get, "models"), ct: Ct)).Dispose();
        (await http.Send(own, ct: Ct)).Dispose();
        (await http.Send(new HttpRequestMessage(HttpMethod.Get, "https://cdn.example.test/image.png"), ct: Ct)).Dispose();
        (await component.GetAsync("https://api.example.test/v1/keys", Ct)).Dispose();

        script.Sends[0].Headers.Should().Contain("vendor-version", "2023-06-01");
        script.Sends[1].Headers.Should().Contain("vendor-version", "beta", "a request that sets the header keeps its own value");
        script.Sends[2].Headers.Should().NotContainKey("vendor-version", "another origin receives none of the profile's headers");
        script.Sends[3].Headers.Should().Contain("vendor-version", "2023-06-01", "the handler sends through the same binding");
    }

    [Fact]
    public void A_fixed_header_that_carries_a_secret_or_has_no_name_is_refused()
    {
        HttpProfile With(string name) => Profile with { Headers = new Dictionary<string, string> { [name] = "v" } };

        FluentActions.Invoking(() => AdapterHttp.Create(With(Header), Route, null, TimeProvider.System)).Should().Throw<ArgumentException>().WithMessage("*CredentialHeader*");
        FluentActions.Invoking(() => AdapterHttp.Create(With("authorization"), Route, null, TimeProvider.System)).Should().Throw<ArgumentException>().WithMessage("*secret*");
        FluentActions.Invoking(() => AdapterHttp.Create(With(" "), Route, null, TimeProvider.System)).Should().Throw<ArgumentException>().WithMessage("*name*");
    }

    [Fact]
    public async Task A_failed_response_is_captured_with_every_secret_the_call_carried_removed()
    {
        var clock = FakeClock.Start();
        HttpFailure? seen = null;
        var echo = $"rejected {Key} for tenant {Tenant} signed {QueryKey} (Bearer sk-fake-0123456789abcdefghij)";
        var script = new HttpScript(clock, HttpScript.Answer(401, echo));
        using var http = AdapterHttp.Create(Profile with { Fail = f => Record(f, ref seen) }, Route, new Secret(Key), clock, script);
        var request = new HttpRequestMessage(HttpMethod.Get, $"models?sig={QueryKey}&page=2");
        request.Headers.TryAddWithoutValidation("x-tenant", Tenant);

        var act = () => http.Send(request, ct: Ct);

        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        failure.Kind.Should().Be(AdapterFailureKind.Unauthenticated);
        seen!.Status.Should().Be(HttpStatusCode.Unauthorized);
        seen.NativeCode.Should().Be("401");
        seen.Capture.Should().Contain("rejected").And.Contain(Redactor.Replacement);
        foreach (var secret in new[] { Key, Tenant, QueryKey, "sk-fake-0123456789abcdefghij" })
        {
            seen.Capture.Should().NotContain(secret);
        }
    }

    [Fact]
    public async Task A_capture_is_bounded()
    {
        var clock = FakeClock.Start();
        HttpFailure? seen = null;
        var script = new HttpScript(clock, HttpScript.Answer(400, new string('x', 50_000)));
        using var http = AdapterHttp.Create(Profile with { Fail = f => Record(f, ref seen) }, Route, null, clock, script);

        var act = () => http.Send(new HttpRequestMessage(HttpMethod.Get, "models"), ct: Ct);

        await act.Should().ThrowAsync<AdapterFailureException>();
        seen!.Capture!.Length.Should().BeLessThanOrEqualTo(Redactor.CaptureLimit);
        seen.Kind.Should().Be(AdapterFailureKind.InvalidRequest);
    }

    [Fact]
    public async Task Send_strips_the_attached_credential_from_the_caller_request_after_completion()
    {
        var clock = FakeClock.Start();
        var script = new HttpScript(clock, HttpScript.Answer(200));
        using var http = AdapterHttp.Create(Profile, Route, new Secret(Key), clock, script);
        using var request = new HttpRequestMessage(HttpMethod.Get, "models");

        (await http.Send(request, ct: Ct)).Dispose();

        script.Sends[0].Headers.Should().Contain(Header, Key);
        request.Headers.Contains(Header).Should().BeFalse("caller-owned HttpRequestMessage must not retain revealed credentials");
    }

    [Fact]
    public async Task A_call_marked_never_captured_hands_over_no_body()
    {
        var clock = FakeClock.Start();
        HttpFailure? seen = null;
        var script = new HttpScript(clock, HttpScript.Answer(403, "signed-url-echo"));
        using var http = AdapterHttp.Create(Profile with { Fail = f => Record(f, ref seen) }, Route, null, clock, script);

        var act = () => http.Send(new HttpRequestMessage(HttpMethod.Get, "blob"), neverCapture: true, ct: Ct);

        await act.Should().ThrowAsync<AdapterFailureException>();
        seen!.Capture.Should().BeNull();
        seen.Kind.Should().Be(AdapterFailureKind.Forbidden);
    }

    [Fact]
    public async Task The_server_codes_decide_the_kind_before_the_status()
    {
        var clock = FakeClock.Start();
        var profile = Profile with
        {
            Failures = new FailureMap(("quota_exhausted", AdapterFailureKind.Forbidden)),
            ReadCodes = body => body.Contains("quota_exhausted", StringComparison.Ordinal) ? ["quota_exhausted"] : []
        };
        var script = new HttpScript(clock, HttpScript.Answer(429, """{"code":"quota_exhausted"}"""));
        using var http = AdapterHttp.Create(profile, Route, null, clock, script);

        var act = () => http.Send(new HttpRequestMessage(HttpMethod.Get, "models"), ct: Ct);

        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        failure.Kind.Should().Be(AdapterFailureKind.Forbidden);
        failure.NativeCode.Should().Be("quota_exhausted");
        failure.RetrySafe.Should().BeFalse();
    }

    [Fact]
    public async Task A_family_kind_the_map_gives_a_body_code_arrives_on_the_exception()
    {
        var clock = FakeClock.Start();
        var profile = Profile with
        {
            Failures = new FailureMap(("content_rejected", new FailureMeaning(AdapterFailureKind.InvalidRequest, SpecFamilyKind.Rejected))),
            ReadCodes = body => body.Contains("content_rejected", StringComparison.Ordinal) ? ["content_rejected"] : []
        };
        var script = new HttpScript(clock, HttpScript.Answer(400, """{"code":"content_rejected"}"""));
        using var http = AdapterHttp.Create(profile, Route, null, clock, script);

        var act = () => http.Send(new HttpRequestMessage(HttpMethod.Post, "infer"), ct: Ct);

        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        failure.Kind.Should().Be(AdapterFailureKind.InvalidRequest);
        failure.Meaning.FamilyKind.Should().Be(SpecFamilyKind.Rejected, "a family refines through the meaning, not a subclass");
        failure.NodeId.Should().BeNull("the client does not know the node");
    }

    private enum SpecFamilyKind
    {
        Rejected
    }

    [Fact]
    public async Task The_default_failure_names_the_call_without_its_query()
    {
        var clock = FakeClock.Start();
        var script = new HttpScript(clock, HttpScript.Answer(404));
        using var http = AdapterHttp.Create(Profile, Route, null, clock, script);

        var act = () => http.Send(new HttpRequestMessage(HttpMethod.Get, $"models/m1?sig={QueryKey}"), ct: Ct);

        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        failure.Message.Should().Be("GET https://api.example.test/v1/models/m1 failed (HTTP 404, NotFound) after 1 attempt(s).");
    }

    [Fact]
    public async Task A_call_that_outlives_the_timeout_surfaces_as_a_timeout()
    {
        var clock = FakeClock.Start();
        var script = new HttpScript(clock, HttpScript.Stall());
        using var http = AdapterHttp.Create(Profile with { Timeout = TimeSpan.FromSeconds(10) }, Route, null, clock, script);

        var act = () => clock.Drive(http.Send(new HttpRequestMessage(HttpMethod.Get, "slow"), ct: Ct), TimeSpan.FromSeconds(1));

        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        failure.Kind.Should().Be(AdapterFailureKind.Timeout);
        failure.NativeCode.Should().BeNull();
    }

    [Fact]
    public async Task A_failed_stream_whose_body_stalls_is_bounded_by_the_timeout()
    {
        var clock = FakeClock.Start();
        var body = new StalledBody();
        var script = new HttpScript(clock, (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = body }));
        using var http = AdapterHttp.Create(Profile with { Timeout = TimeSpan.FromSeconds(10) }, Route, null, clock, script);

        var act = () => clock.Drive(http.Send(new HttpRequestMessage(HttpMethod.Post, "events"), stream: true, ct: Ct), TimeSpan.FromSeconds(1));

        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        failure.Kind.Should().Be(AdapterFailureKind.Timeout);
        body.Reads.Should().BeGreaterThan(0, "the failed body was being read when the deadline expired");
    }

    [Fact]
    public async Task A_cancelled_call_stays_a_cancellation()
    {
        var clock = FakeClock.Start();
        var script = new HttpScript(clock, HttpScript.Stall());
        using var http = AdapterHttp.Create(Profile, Route, null, clock, script);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var sending = http.Send(new HttpRequestMessage(HttpMethod.Get, "slow"), ct: cancel.Token);
        await cancel.CancelAsync();

        var act = async () => await sending;
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Theory]
    [InlineData("http://127.0.0.1:9/")]
    [InlineData("http://10.1.2.3:9/")]
    [InlineData("http://169.254.169.254/")]
    [InlineData("http://100.100.100.200:9/")]
    [InlineData("http://192.0.2.1:9/")]
    [InlineData("http://[::1]:9/")]
    [InlineData("http://[::ffff:127.0.0.1]:9/")]
    [InlineData("http://[fe80::1]:9/")]
    [InlineData("http://[fc00::1]:9/")]
    [InlineData("http://[2001:db8::1]:9/")]
    [InlineData("http://[2002:7f00:1::]:9/")]
    public async Task A_user_directed_endpoint_never_connects_to_a_non_public_address(string address)
    {
        using var http = AdapterHttp.Create(
            new HttpProfile { Timeout = TimeSpan.FromSeconds(30), Retry = RetrySchedule.None, UserDirected = true },
            new Uri(address),
            null,
            TimeProvider.System);

        var act = () => http.Send(new HttpRequestMessage(HttpMethod.Get, "metadata"), ct: Ct);

        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        failure.Kind.Should().Be(AdapterFailureKind.Forbidden);
    }

    [Fact]
    public void A_profile_without_a_finite_timeout_or_with_too_many_retries_is_refused()
    {
        var noTimeout = () => AdapterHttp.Create(new HttpProfile { Timeout = TimeSpan.Zero }, Route, null, TimeProvider.System);
        var endless = () => AdapterHttp.Create(new HttpProfile { Timeout = Timeout.InfiniteTimeSpan }, Route, null, TimeProvider.System);
        var tooMany = () => AdapterHttp.Create(new HttpProfile { Timeout = TimeSpan.FromSeconds(5), Retry = new RetrySchedule { FirstDelay = TimeSpan.FromSeconds(1), MaxDelay = TimeSpan.FromSeconds(1), MaxAttempts = 10 } }, Route, null, TimeProvider.System);

        noTimeout.Should().Throw<ArgumentException>();
        endless.Should().Throw<ArgumentException>();
        tooMany.Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task With_no_credential_header_the_credential_is_bound_and_none_of_it_goes_out()
    {
        var clock = FakeClock.Start();
        var script = new HttpScript(clock, HttpScript.Answer(200), HttpScript.Answer(200));
        using var http = AdapterHttp.Create(Profile with { CredentialHeader = null }, Route, new Secret(Key), clock, script);
        using var component = new HttpClient(http.Handler(), disposeHandler: true);

        (await http.Send(new HttpRequestMessage(HttpMethod.Get, "token"), ct: Ct)).Dispose();
        (await component.GetAsync("https://api.example.test/v1/userinfo", Ct)).Dispose();

        http.HasCredential.Should().BeTrue("the protocol carries it, so the client holds it unsent");
        script.Sends.Should().HaveCount(2).And.OnlyContain(sent =>
            !sent.Headers.Values.Any(value => value.Contains(Key, StringComparison.Ordinal)) &&
            !sent.Uri.OriginalString.Contains(Key, StringComparison.Ordinal));
    }

    [Fact]
    public async Task With_no_credential_header_a_changed_credential_still_rebinds_the_node_client()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["SPEC_BODY_KEY"] = "k1" }).Build();
        using var graph = new AdapterGraph(TimeProvider.System, configuration: configuration);
        var node = graph.Declare(new NodeDeclaration("auth:spec", "auth")
        {
            Route = Route.AbsoluteUri,
            Profile = new AdapterProfile
            {
                Credential = new CredentialResolver().FromEnvironment("SPEC_BODY_KEY"),
                Http = Profile with { CredentialHeader = null }
            }
        });
        var first = node.Http;
        first.Should().NotBeNull();
        first!.HasCredential.Should().BeTrue();

        await node.Recheck(Ct);
        node.Http.Should().BeSameAs(first, "nothing the client is bound to changed");

        configuration["SPEC_BODY_KEY"] = "k2";
        await node.Recheck(Ct);
        node.Http.Should().NotBeSameAs(first);
        node.Http!.HasCredential.Should().BeTrue();
    }

    [Fact]
    public void The_handler_alone_is_offered_for_a_component_that_builds_its_own_client()
    {
        using var handler = AdapterHttp.Handler(Profile, TimeProvider.System);

        handler.Should().BeAssignableTo<DelegatingHandler>();
    }

    [Fact]
    public async Task A_successful_body_larger_than_the_bound_fails_as_an_invalid_response()
    {
        var clock = FakeClock.Start();
        var bounded = Profile with { MaxResponseBytes = 16 };
        var declared = new HttpScript(clock, HttpScript.Answer(200, new string('x', 17)));
        using var http = AdapterHttp.Create(bounded, Route, null, clock, declared);
        var undeclared = new HttpScript(clock, Chunked(17), Chunked(17), Chunked(16));
        using var chunked = AdapterHttp.Create(bounded, Route, null, clock, undeclared);

        var atHeaders = await FluentActions.Awaiting(() => http.Send(new HttpRequestMessage(HttpMethod.Get, "big"), ct: Ct))
            .Should().ThrowAsync<AdapterFailureException>();
        atHeaders.Which.Kind.Should().Be(AdapterFailureKind.InvalidResponse, "a declared length over the bound is refused at once");

        var buffered = await FluentActions.Awaiting(() => chunked.Send(new HttpRequestMessage(HttpMethod.Get, "big"), ct: Ct))
            .Should().ThrowAsync<AdapterFailureException>();
        buffered.Which.Kind.Should().Be(AdapterFailureKind.InvalidResponse, "an undeclared length is counted as it is read");

        using var streamed = await chunked.Send(new HttpRequestMessage(HttpMethod.Get, "big"), stream: true, ct: Ct);
        var read = await FluentActions.Awaiting(() => streamed.Content.ReadAsByteArrayAsync(Ct)).Should().ThrowAsync<Exception>();
        Flatten(read.Which).Should().ContainSingle(e => e is AdapterFailureException && ((AdapterFailureException)e).Kind == AdapterFailureKind.InvalidResponse);

        using var within = await chunked.Send(new HttpRequestMessage(HttpMethod.Get, "small"), ct: Ct);
        (await within.Content.ReadAsByteArrayAsync(Ct)).Should().HaveCount(16);
    }

    [Fact]
    public void A_bound_that_is_not_a_positive_byte_count_is_refused()
    {
        var zero = () => AdapterHttp.Create(Profile with { MaxResponseBytes = 0 }, Route, null, TimeProvider.System);

        zero.Should().Throw<ArgumentException>().WithMessage("*MaxResponseBytes*");
    }

    [Fact]
    public async Task The_handler_of_a_bound_client_sends_through_its_binding()
    {
        var clock = FakeClock.Start();
        var script = new HttpScript(clock, HttpScript.Answer(200, "ok"), HttpScript.Answer(200, "ok"), HttpScript.Answer(200, new string('x', 17)), HttpScript.Answer(200, "ok"));
        using var http = AdapterHttp.Create(Profile with { MaxResponseBytes = 16 }, Route, new Secret(Key), clock, script);
        using var component = new HttpClient(http.Handler(), disposeHandler: true);

        (await component.GetAsync("https://api.example.test/v1/keys", Ct)).Dispose();
        (await component.GetAsync("https://cdn.example.test/keys", Ct)).Dispose();
        var oversized = await FluentActions.Awaiting(() => component.GetAsync("https://api.example.test/v1/big", Ct)).Should().ThrowAsync<Exception>();

        script.Sends[0].Headers.Should().Contain(Header, Key, "the bound credential goes to the route's origin");
        script.Sends[1].Headers.Should().NotContainKey(Header, "another origin never receives the credential");
        Flatten(oversized.Which).Should().Contain(e => e is AdapterFailureException);
        component.Dispose();
        using var after = await http.Send(new HttpRequestMessage(HttpMethod.Get, "after"), ct: Ct);
        after.StatusCode.Should().Be(HttpStatusCode.OK, "disposing the component's client leaves the bound client open");
    }

    private static Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Chunked(int bytes)
        => (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new Undeclared(new byte[bytes]) });

    private static IEnumerable<Exception> Flatten(Exception exception)
    {
        for (Exception? e = exception; e is not null; e = e.InnerException) yield return e;
    }

    /// <summary>A body whose length is not declared.</summary>
    private sealed class Undeclared(byte[] bytes) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(bytes).AsTask();

        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult<Stream>(new MemoryStream(bytes, writable: false));

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    /// <summary>A body of undeclared length that produces nothing until its read is cancelled.</summary>
    private sealed class StalledBody : HttpContent
    {
        public int Reads { get; private set; }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            => SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            Reads++;
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }

        protected override Task<Stream> CreateContentReadStreamAsync() => CreateContentReadStreamAsync(CancellationToken.None);

        protected override async Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken)
        {
            Reads++;
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return Stream.Null;
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private static AdapterFailureException Record(HttpFailure failure, ref HttpFailure? seen)
    {
        seen = failure;
        return new AdapterFailureException(failure.Kind, failure.NativeCode, failure.RetrySafe, "failed", failure.RetryAfter);
    }
}
