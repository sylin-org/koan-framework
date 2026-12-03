using System.Net;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Http;
using Koan.Core.Nodes;
using Koan.Core.Security;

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
    [InlineData("http://[::1]:9/")]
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
    public void A_profile_without_a_finite_timeout_or_a_credential_without_a_header_is_refused()
    {
        var noTimeout = () => AdapterHttp.Create(new HttpProfile { Timeout = TimeSpan.Zero }, Route, null, TimeProvider.System);
        var endless = () => AdapterHttp.Create(new HttpProfile { Timeout = Timeout.InfiniteTimeSpan }, Route, null, TimeProvider.System);
        var tooMany = () => AdapterHttp.Create(new HttpProfile { Timeout = TimeSpan.FromSeconds(5), Retry = new RetrySchedule { FirstDelay = TimeSpan.FromSeconds(1), MaxDelay = TimeSpan.FromSeconds(1), MaxAttempts = 10 } }, Route, null, TimeProvider.System);
        var nowhere = () => AdapterHttp.Create(new HttpProfile { Timeout = TimeSpan.FromSeconds(5) }, Route, new Secret(Key), TimeProvider.System);

        noTimeout.Should().Throw<ArgumentException>();
        endless.Should().Throw<ArgumentException>();
        tooMany.Should().Throw<ArgumentException>();
        nowhere.Should().Throw<ArgumentException>().WithMessage("*CredentialHeader*");
    }

    [Fact]
    public void The_handler_alone_is_offered_for_a_component_that_builds_its_own_client()
    {
        using var handler = AdapterHttp.Handler(Profile, TimeProvider.System);

        handler.Should().BeAssignableTo<DelegatingHandler>();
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
