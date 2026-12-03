using System.Net;
using System.Text;
using System.Text.Json.Serialization;
using Koan.Core.Failures;
using Koan.Core.Http;
using Koan.Core.Nodes;
using Microsoft.Extensions.Time.Testing;

namespace Koan.Tests.Core.Unit.Specs.Http;

/// <summary>
/// <see cref="AdapterHttp"/> retries a call only when its <see cref="RetryScope"/> is Safe (GET and HEAD by default),
/// its body can be sent again, and the failure's kind is transient (a connection failure, 408, 429, 5xx, 529); it waits
/// the server's Retry-After or a doubling backoff on the <see cref="TimeProvider"/>, within the profile's attempt count,
/// and never resends a response whose success headers arrived.
/// </summary>
public sealed class RetryScopeSpec
{
    private static readonly Uri Route = new("https://api.example.test/v1/");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static HttpProfile Profile => new() { Timeout = TimeSpan.FromMinutes(5) };

    [Fact]
    public async Task A_post_without_a_scope_is_sent_once_whatever_the_failure()
    {
        var clock = FakeClock.Start();
        var script = new HttpScript(clock, HttpScript.Answer(503), HttpScript.Answer(200));
        using var http = AdapterHttp.Create(Profile, Route, null, clock, script);

        var act = () => clock.Drive(http.Send(new HttpRequestMessage(HttpMethod.Post, "items"), ct: Ct));

        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        failure.Kind.Should().Be(AdapterFailureKind.Overloaded);
        failure.RetrySafe.Should().BeFalse("a call declared Never is not safe to repeat, whatever its kind");
        script.Sends.Should().ContainSingle();
    }

    [Fact]
    public async Task A_get_is_safe_by_default_and_is_retried_after_a_transient_status()
    {
        var clock = FakeClock.Start();
        var script = new HttpScript(clock, HttpScript.Answer(503), HttpScript.Answer(200, "{}"));
        using var http = AdapterHttp.Create(Profile, Route, null, clock, script);

        using var response = await clock.Drive(http.Send(new HttpRequestMessage(HttpMethod.Get, "items"), ct: Ct));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        script.Sends.Should().HaveCount(2);
        script.Sends.Should().OnlyContain(s => s.Uri == new Uri("https://api.example.test/v1/items"));
    }

    [Fact]
    public async Task An_invalid_response_is_not_transient_and_a_safe_call_does_not_repeat_it()
    {
        var clock = FakeClock.Start();
        var profile = Profile with
        {
            Failures = new FailureMap(("unreadable_reply", AdapterFailureKind.InvalidResponse)),
            ReadCodes = body => body.Contains("unreadable_reply", StringComparison.Ordinal) ? ["unreadable_reply"] : []
        };
        var script = new HttpScript(clock, HttpScript.Answer(503, """{"code":"unreadable_reply"}"""), HttpScript.Answer(200));
        using var http = AdapterHttp.Create(profile, Route, null, clock, script);

        var act = () => clock.Drive(http.Send(new HttpRequestMessage(HttpMethod.Get, "items"), ct: Ct));

        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        failure.Kind.Should().Be(AdapterFailureKind.InvalidResponse);
        failure.RetrySafe.Should().BeFalse("whether an answer that broke its contract took effect is not known");
        AdapterFailureKind.InvalidResponse.IsTransient().Should().BeFalse();
        script.Sends.Should().ContainSingle();
    }

    [Fact]
    public async Task A_get_declared_never_is_sent_once()
    {
        var clock = FakeClock.Start();
        var script = new HttpScript(clock, HttpScript.Answer(500));
        using var http = AdapterHttp.Create(Profile, Route, null, clock, script);

        var act = () => clock.Drive(http.Send(new HttpRequestMessage(HttpMethod.Get, "items"), RetryScope.Never, ct: Ct));

        (await act.Should().ThrowAsync<AdapterFailureException>()).Which.Kind.Should().Be(AdapterFailureKind.Transient);
        script.Sends.Should().ContainSingle();
    }

    [Fact]
    public async Task A_safe_call_waits_the_servers_retry_after_and_sends_the_same_payload_again()
    {
        var clock = FakeClock.Start();
        var script = new HttpScript(
            clock,
            HttpScript.Answer(429, configure: r => r.Headers.TryAddWithoutValidation("Retry-After", "7")),
            HttpScript.Answer(200));
        using var http = AdapterHttp.Create(Profile, Route, null, clock, script);
        var request = new HttpRequestMessage(HttpMethod.Post, "infer") { Content = new ByteArrayContent("ping"u8.ToArray()) };

        using var response = await clock.Drive(http.Send(request, RetryScope.Safe, ct: Ct));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        script.Sends.Should().HaveCount(2).And.OnlyContain(s => s.Body == "ping");
        (script.Sends[1].At - script.Sends[0].At).Should().BeCloseTo(TimeSpan.FromSeconds(7), TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task A_retry_after_longer_than_the_maximum_delay_is_cut_to_it()
    {
        var clock = FakeClock.Start();
        var script = new HttpScript(
            clock,
            HttpScript.Answer(503, configure: r => r.Headers.TryAddWithoutValidation("Retry-After", "3600")),
            HttpScript.Answer(200));
        using var http = AdapterHttp.Create(Profile with { Retry = Profile.Retry with { MaxDelay = TimeSpan.FromSeconds(4) } }, Route, null, clock, script);

        using var response = await clock.Drive(http.Send(new HttpRequestMessage(HttpMethod.Get, "items"), ct: Ct));

        (script.Sends[1].At - script.Sends[0].At).Should().BeCloseTo(TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(1));
    }

    // A server that states its wait in the body (a quota's retry delay), as {"retryDelay":"<seconds>s"}.
    private static HttpProfile BodyWaitProfile => Profile with
    {
        RetryWait = failure => failure.Capture is { } body &&
                               System.Text.RegularExpressions.Regex.Match(body, "\"retryDelay\":\"(\\d+)s\"") is { Success: true } match
            ? TimeSpan.FromSeconds(int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture))
            : null
    };

    [Fact]
    public async Task A_wait_stated_in_the_body_is_honoured_when_there_is_no_retry_after()
    {
        var clock = FakeClock.Start();
        var script = new HttpScript(clock, HttpScript.Answer(429, """{"retryDelay":"12s"}"""), HttpScript.Answer(200));
        using var http = AdapterHttp.Create(BodyWaitProfile, Route, null, clock, script);

        using var response = await clock.Drive(http.Send(new HttpRequestMessage(HttpMethod.Get, "items"), ct: Ct));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (script.Sends[1].At - script.Sends[0].At).Should().BeCloseTo(TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task Retry_after_wins_over_a_wait_stated_in_the_body()
    {
        var clock = FakeClock.Start();
        var script = new HttpScript(
            clock,
            HttpScript.Answer(429, """{"retryDelay":"20s"}""", r => r.Headers.TryAddWithoutValidation("Retry-After", "3")),
            HttpScript.Answer(200));
        using var http = AdapterHttp.Create(BodyWaitProfile, Route, null, clock, script);

        using var response = await clock.Drive(http.Send(new HttpRequestMessage(HttpMethod.Get, "items"), ct: Ct));

        (script.Sends[1].At - script.Sends[0].At).Should().BeCloseTo(TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task A_wait_stated_in_the_body_is_cut_to_the_maximum_delay_and_reported_on_the_failure()
    {
        var clock = FakeClock.Start();
        var script = new HttpScript(
            clock,
            HttpScript.Answer(429, """{"retryDelay":"600s"}"""),
            HttpScript.Answer(429, """{"retryDelay":"600s"}"""));
        var profile = BodyWaitProfile with { Retry = new RetrySchedule { FirstDelay = TimeSpan.FromSeconds(1), MaxDelay = TimeSpan.FromSeconds(5), MaxAttempts = 1 } };
        using var http = AdapterHttp.Create(profile, Route, null, clock, script);

        var act = () => clock.Drive(http.Send(new HttpRequestMessage(HttpMethod.Get, "items"), ct: Ct));

        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        (script.Sends[1].At - script.Sends[0].At).Should().BeCloseTo(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1));
        failure.RetryAfter.Should().Be(TimeSpan.FromSeconds(600), "the failure reports what the server stated");
    }

    [Fact]
    public async Task Attempts_are_bounded_and_the_backoff_doubles_without_a_hint()
    {
        var clock = FakeClock.Start();
        HttpFailure? seen = null;
        var profile = Profile with
        {
            Retry = new RetrySchedule { FirstDelay = TimeSpan.FromSeconds(2), MaxDelay = TimeSpan.FromSeconds(30), MaxAttempts = 2 },
            Fail = f =>
            {
                seen = f;
                return new AdapterFailureException(f.Kind, f.NativeCode, f.RetrySafe, "failed");
            }
        };
        var script = new HttpScript(clock, HttpScript.Answer(500), HttpScript.Answer(502), HttpScript.Answer(504), HttpScript.Answer(200));
        using var http = AdapterHttp.Create(profile, Route, null, clock, script);

        var act = () => clock.Drive(http.Send(new HttpRequestMessage(HttpMethod.Get, "items"), ct: Ct), TimeSpan.FromMilliseconds(250));

        (await act.Should().ThrowAsync<AdapterFailureException>()).Which.Kind.Should().Be(AdapterFailureKind.Timeout, "504 is the last answer");
        script.Sends.Should().HaveCount(3);
        seen!.Attempts.Should().Be(3);
        seen.RetrySafe.Should().BeTrue();
        (script.Sends[1].At - script.Sends[0].At).Should().BeCloseTo(TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(500));
        (script.Sends[2].At - script.Sends[1].At).Should().BeCloseTo(TimeSpan.FromSeconds(4), TimeSpan.FromMilliseconds(500));
    }

    [Fact]
    public async Task A_connection_failure_on_a_safe_call_is_retried()
    {
        var clock = FakeClock.Start();
        var script = new HttpScript(clock, HttpScript.Refuse(), HttpScript.Answer(200));
        using var http = AdapterHttp.Create(Profile, Route, null, clock, script);

        using var response = await clock.Drive(http.Send(new HttpRequestMessage(HttpMethod.Get, "items"), ct: Ct));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        script.Sends.Should().HaveCount(2);
    }

    [Fact]
    public async Task A_connection_failure_on_a_call_that_may_not_repeat_surfaces_as_unreachable()
    {
        var clock = FakeClock.Start();
        var script = new HttpScript(clock, HttpScript.Refuse());
        using var http = AdapterHttp.Create(Profile, Route, null, clock, script);

        var act = () => clock.Drive(http.Send(new HttpRequestMessage(HttpMethod.Post, "items"), ct: Ct));

        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        failure.Kind.Should().Be(AdapterFailureKind.Unreachable);
        failure.RetrySafe.Should().BeFalse();
        script.Sends.Should().ContainSingle();
    }

    [Fact]
    public async Task A_body_that_cannot_be_sent_again_is_sent_once_even_when_safe()
    {
        var clock = FakeClock.Start();
        var script = new HttpScript(clock, HttpScript.Answer(503), HttpScript.Answer(200));
        using var http = AdapterHttp.Create(Profile, Route, null, clock, script);
        var request = new HttpRequestMessage(HttpMethod.Post, "upload") { Content = new StreamContent(new MemoryStream("once"u8.ToArray())) };

        var act = () => clock.Drive(http.Send(request, RetryScope.Safe, ct: Ct));

        await act.Should().ThrowAsync<AdapterFailureException>();
        script.Sends.Should().ContainSingle();
    }

    [Fact]
    public async Task A_json_document_is_serialized_from_its_type_information_and_can_be_sent_again()
    {
        var clock = FakeClock.Start();
        var script = new HttpScript(clock, HttpScript.Answer(429), HttpScript.Answer(200));
        using var http = AdapterHttp.Create(Profile, Route, null, clock, script);

        using var response = await clock.Drive(http.Send(
            HttpMethod.Post, "probes", new Probe("p1", 3), ProbeJson.Default.Probe, RetryScope.Safe, ct: Ct));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        script.Sends.Should().HaveCount(2).And.OnlyContain(s => s.Body == """{"name":"p1","count":3}""");
    }

    [Fact]
    public async Task A_stream_is_retried_before_its_headers_and_never_after_they_arrive()
    {
        var clock = FakeClock.Start();
        var script = new HttpScript(
            clock,
            HttpScript.Answer(503),
            (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new BrokenContent() }),
            HttpScript.Answer(200, "never sent"));
        using var http = AdapterHttp.Create(Profile, Route, null, clock, script);

        using var response = await clock.Drive(http.Send(new HttpRequestMessage(HttpMethod.Get, "events"), stream: true, ct: Ct));
        var read = async () => await response.Content.ReadAsStringAsync(Ct);

        (await read.Should().ThrowAsync<HttpRequestException>()).WithInnerException<IOException>();
        script.Sends.Should().HaveCount(2, "the 503 was retried; the stream that broke after its headers was not");
    }

    public sealed record Probe(string Name, int Count);

    private sealed class BrokenContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context)
            => Task.FromException(new IOException("The stream broke mid-body (scripted)."));

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(RetryScopeSpec.Probe))]
internal sealed partial class ProbeJson : JsonSerializerContext;
