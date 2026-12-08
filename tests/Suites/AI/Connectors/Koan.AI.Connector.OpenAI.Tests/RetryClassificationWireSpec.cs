using Koan.Core.Failures;
using System.Net;
using Koan.AI.Connector.OpenAI.Options;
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
    private readonly WaitRecordingClock _clock = new();
    private EnvironmentScope? _environment;
    private AiWireServer _server = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // T4: open the test's host flow in the constructor, so the host InitializeAsync builds joins it.
    private readonly IDisposable _hostFlow = Koan.Core.Hosting.App.AppHost.OpenFlow();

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

    [Theory]
    [InlineData("insufficient_quota")]
    [InlineData("billing_error")]
    public async Task OpenAI_429_account_failure_is_sent_once_and_surfaces_Forbidden(string code)
    {
        var profile = OpenAiWireProfile.Instance;
        var body = OpenAiQuotaBody.Replace("insufficient_quota", code, StringComparison.Ordinal);
        _server.Enqueue("POST", profile.ChatPath, AiWireResponse.Json(429, body).WithHeader("Retry-After", "20"));
        _server.Enqueue("POST", profile.ChatPath, AiWireResponse.Json(
            ChatCompletionsWire.Completion(profile.ChatModel, "Must not be reached.", promptTokens: 1, completionTokens: 1)));
        var adapter = await CreateAdapter(profile);

        var act = () => _clock.Drive(adapter.Chat(UserRequest(), Ct), Ct);

        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        failure.NodeId.Should().Be(AiFailure.NodeIdOf(profile.ProviderId));
        failure.Kind.Should().Be(AdapterFailureKind.Forbidden);
        failure.Message.Should().Contain("HTTP 429");
        failure.NativeCode.Should().Be(code);
        failure.Message.Should().Contain("You exceeded your current quota");
        failure.Kind.IsTransient().Should().BeFalse();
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
        var adapter = await CreateAdapter(profile);

        var act = () => _clock.Drive(adapter.Chat(UserRequest(), Ct), Ct);

        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        failure.NodeId.Should().Be(AiFailure.NodeIdOf(profile.ProviderId));
        failure.Kind.Should().Be(AdapterFailureKind.Forbidden);
        failure.Message.Should().Contain("HTTP 429");
        failure.NativeCode.Should().Be("1113");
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
        var adapter = await CreateAdapter(profile);

        var response = await _clock.Drive(adapter.Chat(UserRequest(), Ct), Ct);

        response.Text.Should().Be("After the wait.");
        var sends = _server.Exchanges;
        sends.Should().HaveCount(2);
        sends.Select(static e => e.Status).Should().Equal(429, 200);
        sends[1].Body.Should().Be(sends[0].Body, "the replayed request carries the same payload");
        _clock.Delays.Should().Equal(TimeSpan.FromSeconds(2));
    }

    // The provider's adapter with its node up on a bare graph, on the spec's clock and retry policy.
    private async Task<IChat> CreateAdapter(WireProfile profile)
    {
        var baseUrl = profile.BaseUrlFor(_server);
        var node = await WireNode.Ready<IChat>(
            graph => profile is GlmWireProfile
                ? GlmAdapter.Create(new GlmOptions { ApiKey = profile.FakeKey, BaseUrl = baseUrl }, Retry, graph)
                : new OpenAiAdapter(new OpenAiOptions { ApiKey = profile.FakeKey, BaseUrl = baseUrl }, Retry, graph),
            _clock);
        _adapters.Add(node);
        return node.Adapter;
    }

    private static AiChatRequest UserRequest() => new()
    {
        Messages = [new AiMessage("user", "Count to one.")]
    };
}
