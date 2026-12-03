using Koan.Core.Failures;
using System.Net;
using Koan.AI.Connector.Anthropic.Tests.Support;
using Koan.AI.Connectors.Testing;
using Koan.AI.Contracts.Models;
using Koan.AI.Resilience;

namespace Koan.AI.Connector.Anthropic.Tests;

/// <summary>
/// Transient retry, failure classification, and redaction over real HTTP: the adapter runs on the same retrying
/// client the module builds, and every retry wait is read from an injected clock rather than slept.
/// </summary>
public sealed class AnthropicFailureWireSpec : IAsyncLifetime
{
    private AiWireServer _server = null!;

    public async ValueTask InitializeAsync() => _server = await AiWireServer.Start(TestContext.Current.CancellationToken);

    public async ValueTask DisposeAsync() => await _server.DisposeAsync();

    private static AiChatRequest Hello() => new() { Messages = [new AiMessage("user", "Say hello.")] };

    [Fact]
    public async Task Status_429_with_Retry_After_is_retried_after_the_requested_wait_then_succeeds()
    {
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath,
            AiWireResponse.Json(429, AnthropicWire.Error("rate_limit_error", "Number of request tokens has exceeded your per-minute rate limit"))
                .WithHeader("Retry-After", "7"));
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath, AiWireResponse.Json(AnthropicWire.TextMessage("after the wait", 3, 2)));
        var clock = new RecordingTimeProvider(AnthropicWire.Now);
        using var adapter = AnthropicWire.Adapter(_server, clock, new AiRetryOptions());

        var response = await adapter.Chat(Hello(), TestContext.Current.CancellationToken);

        response.Text.Should().Be("after the wait");
        var sends = AnthropicWire.MessagesRequests(_server);
        sends.Select(static e => e.Status).Should().Equal(429, 200);
        sends[1].Body.Should().Be(sends[0].Body, "the retry replays the identical payload");
        sends[1].Header("x-api-key").Should().Be(AnthropicWire.FakeKey);
        clock.Delays.Should().Equal(TimeSpan.FromSeconds(7));
    }

    [Fact]
    public async Task Status_529_overloaded_without_Retry_After_backs_off_then_succeeds()
    {
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath,
            AiWireResponse.Json(529, AnthropicWire.Error("overloaded_error", "Overloaded")));
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath, AiWireResponse.Json(AnthropicWire.TextMessage("recovered", 3, 2)));
        var clock = new RecordingTimeProvider(AnthropicWire.Now);
        using var adapter = AnthropicWire.Adapter(_server, clock, new AiRetryOptions { BaseDelayMilliseconds = 250 });

        var response = await adapter.Chat(Hello(), TestContext.Current.CancellationToken);

        response.Text.Should().Be("recovered");
        AnthropicWire.MessagesRequests(_server).Select(static e => e.Status).Should().Equal(529, 200);
        clock.Delays.Should().Equal(TimeSpan.FromMilliseconds(250));
    }

    [Fact]
    public async Task Persistent_529_stops_at_MaxAttempts_and_surfaces_Overloaded()
    {
        _server.Handle(
            static e => e.Path == AnthropicWire.MessagesPath,
            static _ => AiWireResponse.Json(529, AnthropicWire.Error("overloaded_error", "Overloaded")));
        var clock = new RecordingTimeProvider(AnthropicWire.Now);
        using var adapter = AnthropicWire.Adapter(_server, clock, new AiRetryOptions { MaxAttempts = 2, BaseDelayMilliseconds = 100 });

        var act = async () => await adapter.Chat(Hello(), TestContext.Current.CancellationToken);

        var failure = (await act.Should().ThrowAsync<AiProviderException>()).Which;
        failure.Provider.Should().Be("anthropic");
        failure.Kind.Should().Be(AdapterFailureKind.Overloaded);
        failure.IsTransient.Should().BeTrue();
        failure.StatusCode.Should().Be((HttpStatusCode)529);
        failure.ProviderErrorCode.Should().Be("overloaded_error");
        failure.Attempts.Should().Be(2);
        AnthropicWire.MessagesRequests(_server).Should().HaveCount(2);
        clock.Delays.Should().Equal(TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public async Task Overloaded_error_event_inside_a_200_stream_surfaces_the_shared_exception_after_earlier_deltas()
    {
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath, AiWireResponse.Sse(AiWireSse.Anthropic(
            ("message_start", """{"type":"message_start","message":{"model":"claude-wire-test-model"}}"""),
            ("content_block_delta", """{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"Partial"}}"""),
            ("error", """{"type":"error","error":{"type":"overloaded_error","message":"Overloaded"}}"""),
            ("content_block_delta", """{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":" never"}}"""))));
        var logger = new CapturingLogger<AnthropicAdapter>();
        var clock = new RecordingTimeProvider(AnthropicWire.Now);
        using var adapter = AnthropicWire.Adapter(_server, clock, new AiRetryOptions(), logger: logger);

        var received = new List<string?>();
        var act = async () =>
        {
            await foreach (var chunk in adapter.Stream(Hello(), TestContext.Current.CancellationToken))
            {
                received.Add(chunk.DeltaText);
            }
        };

        var failure = (await act.Should().ThrowAsync<AiProviderException>()).Which;
        received.Should().Equal("Partial");
        failure.Kind.Should().Be(AdapterFailureKind.Overloaded);
        failure.ProviderErrorCode.Should().Be("overloaded_error");
        failure.Message.Should().Contain("anthropic").And.Contain("stream");
        AnthropicWire.MessagesRequests(_server).Should().ContainSingle("a stream whose 200 headers arrived is never resent");
        clock.Delays.Should().BeEmpty();
        logger.Lines.Should().ContainSingle(line => line.Contains("overloaded_error", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Status_401_authentication_error_is_Unauthenticated_names_the_key_setting_and_leaks_nothing()
    {
        // The upstream body echoes the key, as a careless proxy might; none of it may survive.
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath, AiWireResponse.Json(401,
            AnthropicWire.Error("authentication_error", "invalid x-api-key " + AnthropicWire.FakeKey)));
        var logger = new CapturingLogger<AnthropicAdapter>();
        var clock = new RecordingTimeProvider(AnthropicWire.Now);
        using var adapter = AnthropicWire.Adapter(_server, clock, new AiRetryOptions(), logger: logger);

        var act = async () => await adapter.Chat(Hello(), TestContext.Current.CancellationToken);

        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which
            .Should().BeOfType<AiProviderException>().Which;
        failure.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        failure.Kind.Should().Be(AdapterFailureKind.Unauthenticated);
        failure.IsTransient.Should().BeFalse();
        failure.ProviderErrorCode.Should().Be("authentication_error");
        failure.Message.Should().Contain("ANTHROPIC_API_KEY").And.Contain("Koan:Ai:Anthropic:ApiKey");
        failure.Message.Should().NotContain(AnthropicWire.FakeKey);
        failure.ToString().Should().NotContain(AnthropicWire.FakeKey);
        (failure.ProviderMessage ?? string.Empty).Should().NotContain(AnthropicWire.FakeKey);

        AnthropicWire.MessagesRequests(_server).Should().ContainSingle("401 is not transient");
        clock.Delays.Should().BeEmpty();
        logger.Lines.Should().NotBeEmpty();
        logger.Lines.Should().OnlyContain(line =>
            !line.Contains(AnthropicWire.FakeKey, StringComparison.Ordinal) &&
            !line.Contains("invalid x-api-key", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Status_400_invalid_request_is_not_retried()
    {
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath, AiWireResponse.Json(400,
            AnthropicWire.Error("invalid_request_error", "max_tokens: must be greater than 0")));
        var clock = new RecordingTimeProvider(AnthropicWire.Now);
        using var adapter = AnthropicWire.Adapter(_server, clock, new AiRetryOptions());

        var act = async () => await adapter.Chat(Hello(), TestContext.Current.CancellationToken);

        var failure = (await act.Should().ThrowAsync<AiProviderException>()).Which;
        failure.Kind.Should().Be(AdapterFailureKind.InvalidRequest);
        failure.ProviderErrorCode.Should().Be("invalid_request_error");
        AnthropicWire.MessagesRequests(_server).Should().ContainSingle();
        clock.Delays.Should().BeEmpty();
    }
}
