using AwesomeAssertions;
using Koan.AI.Web.Tests.Support;
using Xunit;

namespace Koan.AI.Web.Tests;

public sealed class AiChatOverrideWireSpec
{
    // A request arriving over HTTP cannot choose the outbound URL.
    [Fact]
    public async Task Chat_over_http_does_not_let_the_caller_choose_the_outbound_url()
    {
        var alpha = new StubAiAdapter("alpha");
        await using var host = await AiWebTestHost.Start(AiWebTestHost.Test, alpha);
        using var client = host.CreateClient();
        var ct = TestContext.Current.CancellationToken;

        const string body = """
            {
              "messages": [ { "role": "user", "content": "hello" } ],
              "overrideUrl": "http://127.0.0.1:9/caller-chosen",
              "overrideProvider": "alpha"
            }
            """;
        using var response = await client.SendAsync(AiWebWire.Post("/ai/chat", body), ct);

        var status = (int)response.StatusCode;
        var received = alpha.ChatRequests;
        var seen = received.Count == 1 ? received[0] : null;
        var route = seen?.InternalConnectionString;
        var rejected = status is >= 400 and < 500;
        // The request type has no route member, so the body's is ignored and election serves from the source's own route.
        var neutralised = received.Count == 1
            && route == AiWebTestSources.MemberUrl("alpha");

        (rejected || neutralised).Should().BeTrue(
            "the caller must not pick the outbound URL (status {0}, adapter requests {1}, route the adapter saw '{2}')",
            status, received.Count, route);
    }
}
