using System.Net;
using AwesomeAssertions;
using Koan.AI.Web.Tests.Support;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.AI.Web.Tests;

/// <summary>
/// What an HTTP caller may ask of the AI pipeline: a bounded output and input, a model name that is a name, the source
/// and vendor options only where the operator allows them, and the election only for an operator.
/// </summary>
public sealed class AiCallerBoundarySpec
{
    private const string ChatPath = "/ai/chat";

    private const string RoutedBody = """
        {
          "messages": [ { "role": "user", "content": "hello" } ],
          "route": { "source": "beta" },
          "options": { "top_k": 5 }
        }
        """;

    private static void AddTestAuthentication(IServiceCollection services)
        => services
            .AddAuthentication(AiWebTestAuthHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, AiWebTestAuthHandler>(AiWebTestAuthHandler.SchemeName, _ => { });

    private static HttpRequestMessage Authenticated(HttpRequestMessage request)
    {
        request.Headers.TryAddWithoutValidation("Authorization", "Test operator-1");
        return request;
    }

    [Fact]
    public async Task Production_ignores_the_callers_source_and_vendor_options_until_the_operator_consents()
    {
        var ct = TestContext.Current.CancellationToken;

        var refused = new StubAiAdapter("alpha", priority: 70);
        var refusedOther = new StubAiAdapter("beta", priority: 60);
        await using (var host = await AiWebTestHost.Start(
                         AiWebTestHost.Production,
                         [refused, refusedOther],
                         AddTestAuthentication,
                         settings: null))
        {
            using var client = host.CreateClient();
            using var response = await client.SendAsync(Authenticated(AiWebWire.Post(ChatPath, RoutedBody)), ct);

            response.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        refusedOther.ChatRequests.Should().BeEmpty("election, not the caller, chooses the source in Production");
        var elected = refused.ChatRequests.Should().ContainSingle().Subject;
        elected.Route.Should().BeNull();
        elected.Options!.VendorOptions.Should().BeNull("the caller's provider payload fields are not forwarded");

        var consentedFirst = new StubAiAdapter("alpha", priority: 70);
        var consentedChosen = new StubAiAdapter("beta", priority: 60);
        await using (var host = await AiWebTestHost.Start(
                         AiWebTestHost.Production,
                         [consentedFirst, consentedChosen],
                         AddTestAuthentication,
                         new Dictionary<string, string?> { ["Koan:AI:Web:AllowCallerRoutingInProduction"] = "true" }))
        {
            using var client = host.CreateClient();
            using var response = await client.SendAsync(Authenticated(AiWebWire.Post(ChatPath, RoutedBody)), ct);

            response.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        consentedFirst.ChatRequests.Should().BeEmpty();
        var chosen = consentedChosen.ChatRequests.Should().ContainSingle().Subject;
        chosen.Route!.Source.Should().Be("beta");
        chosen.Options!.VendorOptions!["top_k"].GetInt32().Should().Be(5);
    }

    [Fact]
    public async Task Chat_output_tokens_are_capped_whether_the_caller_asks_for_more_or_for_nothing()
    {
        var alpha = new StubAiAdapter("alpha");
        await using var host = await AiWebTestHost.Start(
            AiWebTestHost.Test,
            [alpha],
            configureServices: null,
            settings: new Dictionary<string, string?> { ["Koan:AI:Web:MaxOutputTokens"] = "64" });
        using var client = host.CreateClient();
        var ct = TestContext.Current.CancellationToken;

        using var greedy = await client.SendAsync(
            AiWebWire.Post(ChatPath, """{ "messages": [ { "role": "user", "content": "a" } ], "options": { "maxOutputTokens": 100000 } }"""), ct);
        using var silent = await client.SendAsync(
            AiWebWire.Post(ChatPath, """{ "messages": [ { "role": "user", "content": "b" } ] }"""), ct);
        using var modest = await client.SendAsync(
            AiWebWire.Post(ChatPath, """{ "messages": [ { "role": "user", "content": "c" } ], "options": { "maxOutputTokens": 8 } }"""), ct);

        greedy.StatusCode.Should().Be(HttpStatusCode.OK);
        silent.StatusCode.Should().Be(HttpStatusCode.OK);
        modest.StatusCode.Should().Be(HttpStatusCode.OK);
        alpha.ChatRequests.Select(request => request.Options!.MaxOutputTokens).Should().Equal(64, 64, 8);
    }

    [Fact]
    public async Task Oversized_chat_and_embeddings_bodies_answer_413_without_reaching_the_adapter()
    {
        var alpha = new StubAiAdapter("alpha");
        await using var host = await AiWebTestHost.Start(
            AiWebTestHost.Test,
            [alpha],
            configureServices: null,
            settings: new Dictionary<string, string?>
            {
                ["Koan:AI:Web:MaxInputCharacters"] = "10",
                ["Koan:AI:Web:MaxEmbeddingInputs"] = "2"
            });
        using var client = host.CreateClient();
        var ct = TestContext.Current.CancellationToken;

        using var chat = await client.SendAsync(
            AiWebWire.Post(ChatPath, """{ "messages": [ { "role": "user", "content": "01234567890" } ] }"""), ct);
        using var tooManyInputs = await client.SendAsync(
            AiWebWire.Post("/ai/embeddings", """{ "input": ["a", "b", "c"] }"""), ct);
        using var tooManyCharacters = await client.SendAsync(
            AiWebWire.Post("/ai/embeddings", """{ "input": ["012345", "012345"] }"""), ct);
        using var within = await client.SendAsync(
            AiWebWire.Post("/ai/embeddings", """{ "input": ["a", "b"] }"""), ct);

        chat.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        tooManyInputs.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        tooManyCharacters.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        within.StatusCode.Should().Be(HttpStatusCode.OK);
        alpha.ChatRequests.Should().BeEmpty();
        alpha.EmbedRequests.Should().ContainSingle();
    }

    [Fact]
    public async Task A_model_name_that_reads_as_a_switch_is_refused_before_any_adapter_sees_it()
    {
        var alpha = new StubAiAdapter("alpha");
        await using var host = await AiWebTestHost.Start(AiWebTestHost.Test, alpha);
        using var client = host.CreateClient();
        var ct = TestContext.Current.CancellationToken;

        using var chat = await client.SendAsync(
            AiWebWire.Post(ChatPath, """{ "messages": [ { "role": "user", "content": "hi" } ], "model": "--dangerous" }"""), ct);
        using var embed = await client.SendAsync(
            AiWebWire.Post("/ai/embeddings", """{ "input": ["hi"], "model": "-x" }"""), ct);

        chat.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        embed.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        alpha.ChatRequests.Should().BeEmpty();
        alpha.EmbedRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task Source_selection_is_model_management_closed_in_Production_until_enabled_and_authenticated()
    {
        var ct = TestContext.Current.CancellationToken;
        const string body = """{ "reset": true }""";

        await using (var closed = await AiWebTestHost.Start(
                         AiWebTestHost.Production,
                         [new StubAiAdapter("alpha")],
                         AddTestAuthentication,
                         settings: null))
        {
            using var client = closed.CreateClient();
            using var response = await client.SendAsync(Authenticated(AiWebWire.Post("/ai/sources/select", body)), ct);

            response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "an authenticated Production caller cannot replace the host's election");
        }

        await using (var enabled = await AiWebTestHost.Start(
                         AiWebTestHost.Production,
                         [new StubAiAdapter("alpha")],
                         AddTestAuthentication,
                         new Dictionary<string, string?> { ["Koan:AI:Web:EnableModelManagement"] = "true" }))
        {
            using var client = enabled.CreateClient();
            using var anonymous = await client.SendAsync(AiWebWire.Post("/ai/sources/select", body), ct);
            using var authenticated = await client.SendAsync(Authenticated(AiWebWire.Post("/ai/sources/select", body)), ct);

            anonymous.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            authenticated.StatusCode.Should().Be(HttpStatusCode.OK);
        }
    }
}
