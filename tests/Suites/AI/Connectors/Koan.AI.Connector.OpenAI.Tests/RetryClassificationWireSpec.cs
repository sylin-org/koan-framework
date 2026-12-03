using Koan.Core.Failures;
using System.Net;
using Koan.AI.Connector.OpenAI.Tests.Support;
using Koan.AI.Connectors.Testing;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Resilience;

namespace Koan.AI.Connector.OpenAI.Tests;

/// <summary>
/// The transient retry handler's 429 classification over the real loopback wire (Kestrel, real sockets, a chunked
/// error body with no declared length): an exhausted quota or balance answers after exactly one request and surfaces as
/// <see cref="AdapterFailureKind.Forbidden"/> through the adapter's own failure path, which still reads the intact
/// body; a genuine rate limit is still retried after its <c>Retry-After</c>. Waits are recorded, never timed.
/// </summary>
public sealed class RetryClassificationWireSpec : IAsyncLifetime
{
    private const string OpenAiQuotaBody =
        """{"error":{"message":"You exceeded your current quota, please check your plan and billing details.","type":"insufficient_quota","param":null,"code":"insufficient_quota"}}""";

    private const string GlmBalanceBody =
        """{"error":{"code":"1113","message":"Insufficient balance or no resource package. Please recharge."}}""";

    private static readonly AiRetryOptions Retry = new()
    {
        Enabled = true,
        MaxAttempts = 3,
        MaxDelaySeconds = 30,
        BaseDelayMilliseconds = 250
    };

    private readonly List<IDisposable> _adapters = [];
    private readonly RecordingTimeProvider _clock = new();
    private EnvironmentScope? _environment;
    private AiWireServer _server = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _environment = EnvironmentScope.WithoutProviderKeys();
        _server = await AiWireServer.Start(Ct);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var adapter in _adapters)
        {
            adapter.Dispose();
        }

        await _server.DisposeAsync();
        _environment?.Dispose();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task OpenAI_429_insufficient_quota_is_sent_once_and_surfaces_Forbidden()
    {
        var profile = OpenAiWireProfile.Instance;
        _server.Enqueue("POST", profile.ChatPath, AiWireResponse.Json(429, OpenAiQuotaBody).WithHeader("Retry-After", "20"));
        _server.Enqueue("POST", profile.ChatPath, AiWireResponse.Json(
            ChatCompletionsWire.Completion(profile.ChatModel, "Must not be reached.", promptTokens: 1, completionTokens: 1)));
        var adapter = CreateAdapter(profile);

        var act = () => adapter.Chat(UserRequest(), Ct);

        var failure = (await act.Should().ThrowAsync<AiProviderException>()).Which;
        failure.Provider.Should().Be(profile.ProviderId);
        failure.Kind.Should().Be(AdapterFailureKind.Forbidden);
        failure.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        failure.ProviderErrorCode.Should().Be("insufficient_quota");
        failure.ProviderMessage.Should().StartWith("You exceeded your current quota");
        failure.Attempts.Should().Be(1);
        failure.IsTransient.Should().BeFalse();
        failure.Message.Should().Contain(profile.KeyVariable).And.NotContain(profile.FakeKey);
        _server.Exchanges.Should().ContainSingle("an exhausted quota does not clear by waiting")
            .Which.Status.Should().Be(429);
        _clock.Delays.Should().BeEmpty();
    }

    [Fact]
    public async Task GLM_429_business_code_1113_is_sent_once_and_surfaces_Forbidden()
    {
        var profile = GlmWireProfile.Instance;
        _server.Enqueue("POST", profile.ChatPath, AiWireResponse.Json(429, GlmBalanceBody));
        _server.Enqueue("POST", profile.ChatPath, AiWireResponse.Json(
            ChatCompletionsWire.Completion(profile.ChatModel, "Must not be reached.", promptTokens: 1, completionTokens: 1)));
        var adapter = CreateAdapter(profile);

        var act = () => adapter.Chat(UserRequest(), Ct);

        var failure = (await act.Should().ThrowAsync<AiProviderException>()).Which;
        failure.Provider.Should().Be(profile.ProviderId);
        failure.Kind.Should().Be(AdapterFailureKind.Forbidden);
        failure.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        failure.ProviderErrorCode.Should().Be("1113");
        failure.Attempts.Should().Be(1);
        failure.Message.Should().Contain(profile.KeyVariable).And.NotContain(profile.FakeKey);
        _server.Exchanges.Should().ContainSingle("an exhausted GLM balance does not clear by waiting")
            .Which.Path.Should().Be(profile.ChatPath);
        _clock.Delays.Should().BeEmpty();
    }

    [Fact]
    public async Task OpenAI_429_rate_limit_exceeded_with_Retry_After_is_retried()
    {
        var profile = OpenAiWireProfile.Instance;
        _server.Enqueue("POST", profile.ChatPath, AiWireResponse.Json(429, profile.RateLimitedBody).WithHeader("Retry-After", "2"));
        _server.Enqueue("POST", profile.ChatPath, AiWireResponse.Json(
            ChatCompletionsWire.Completion(profile.ChatModel, "After the wait.", promptTokens: 5, completionTokens: 3)));
        var adapter = CreateAdapter(profile);

        var response = await adapter.Chat(UserRequest(), Ct);

        response.Text.Should().Be("After the wait.");
        var sends = _server.Exchanges;
        sends.Should().HaveCount(2);
        sends.Select(static e => e.Status).Should().Equal(429, 200);
        sends[1].Body.Should().Be(sends[0].Body, "the replayed request carries the same payload");
        _clock.Delays.Should().Equal(TimeSpan.FromSeconds(2));
    }

    private IChatAdapter CreateAdapter(WireProfile profile)
    {
        var adapter = profile.CreateAdapter(_server, Retry, _clock);
        if (adapter is IDisposable disposable)
        {
            _adapters.Add(disposable);
        }

        return adapter;
    }

    private static AiChatRequest UserRequest() => new()
    {
        Messages = [new AiMessage("user", "Count to one.")]
    };
}
