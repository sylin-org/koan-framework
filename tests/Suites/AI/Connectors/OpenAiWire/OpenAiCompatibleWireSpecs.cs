using Koan.Core.Failures;
using System.Net;
using System.Text.Json;
using Koan.AI.Catalog;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;
using Koan.AI.Resilience;
using Koan.Core.Nodes;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.AI.Connectors.Testing.OpenAiWire;

/// <summary>
/// Wire-protocol conformance for every provider served over the OpenAI chat-completions wire, run once per
/// <see cref="WireProfile"/> (<c>openai</c>, <c>glm</c>, <c>lmstudio</c>, <c>llamacpp</c>) against a real loopback
/// Kestrel server: real sockets, real headers, real SSE framing. The adapter is the node's, from a started host, on
/// the client compose bound; a direct cell names its model, as the layer would. Each cell asserts what crossed the wire (method, path, headers, JSON fields) and what the
/// adapter or the <c>Ai</c> facade returned. Waits are asserted through <see cref="WaitRecordingClock"/>, never by
/// measuring time. OpenAiMediaWireSpec proves the OpenAI media endpoints, vision and PDF payloads. These cells add
/// streaming, retry, failure shape, the tool
/// loop, and the GLM dialect.
/// </summary>
public abstract class OpenAiCompatibleWireSpecs : IAsyncLifetime
{
    private static readonly AiRetryOptions DefaultRetry = new()
    {
        Enabled = true,
        MaxAttempts = 3,
        MaxDelaySeconds = 30,
        BaseDelayMilliseconds = 250
    };

    private readonly List<AiWireHost> _hosts = [];
    private EnvironmentScope? _environment;

    protected abstract WireProfile Profile { get; }

    protected AiWireServer Server { get; private set; } = null!;

    protected WaitRecordingClock Clock { get; } = new();

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    // T4: open the test's host flow in the constructor, so the host InitializeAsync builds joins it.
    private readonly IDisposable _hostFlow = Koan.Core.Hosting.App.AppHost.OpenFlow();

    public async ValueTask InitializeAsync()
    {
        // Machine keys must never reach a hermetic cell.
        _environment = EnvironmentScope.WithoutProviderKeys();
        Server = await AiWireServer.Start(Ct);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var host in _hosts)
        {
            await host.DisposeAsync();
        }

        await Server.DisposeAsync();
        _environment?.Dispose();
        GC.SuppressFinalize(this);
    }

    // ------------------------------------------------------------------------------------------------------------
    // Chat
    // ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Chat_posts_model_and_messages_with_bearer_auth_and_maps_usage()
    {
        Server.Enqueue("POST", Profile.ChatPath, AiWireResponse.Json(
            ChatCompletionsWire.Completion(Profile.ChatModel, "Wire hello.", promptTokens: 11, completionTokens: 7)));
        var adapter = await CreateAdapter();

        var response = await adapter.Chat(new AiChatRequest
        {
            Model = Profile.ChatModel,
            Messages = [new AiMessage("system", "Be terse."), new AiMessage("user", "Say hello.")],
            Options = new AiPromptOptions { MaxOutputTokens = 32, Temperature = 0.2 }
        }, Ct);

        response.Text.Should().Be("Wire hello.");
        response.TokensIn.Should().Be(11);
        response.TokensOut.Should().Be(7);
        response.Model.Should().Be(Profile.ChatModel);
        response.AdapterId.Should().Be(Profile.ProviderId);
        response.Finish.Should().Be(AiFinishReason.Stop);
        response.NativeFinish.Should().Be("stop");

        var exchange = Sent.Should().ContainSingle().Which;
        exchange.Method.Should().Be("POST");
        exchange.Path.Should().Be(Profile.ChatPath);
        exchange.Header("Authorization").Should().Be($"Bearer {Profile.FakeKey}");
        exchange.Header("Content-Type").Should().StartWith("application/json");
        foreach (var (name, value) in Profile.AccountHeaders)
        {
            exchange.Header(name).Should().Be(value);
        }

        if (Profile.AccountHeaders.Count == 0)
        {
            exchange.Header("OpenAI-Organization").Should().BeNull();
            exchange.Header("OpenAI-Project").Should().BeNull();
        }

        var json = exchange.RequireJson();
        json.GetProperty("model").GetString().Should().Be(Profile.ChatModel);
        json.GetProperty("stream").GetBoolean().Should().BeFalse();
        json.GetProperty("max_tokens").GetInt32().Should().Be(32);
        json.GetProperty("temperature").GetDouble().Should().Be(0.2);
        json.TryGetProperty("response_format", out _).Should().BeFalse();

        var messages = json.GetProperty("messages");
        messages.GetArrayLength().Should().Be(2);
        messages[0].GetProperty("role").GetString().Should().Be("system");
        messages[0].GetProperty("content").GetString().Should().Be("Be terse.");
        messages[1].GetProperty("role").GetString().Should().Be("user");
        messages[1].GetProperty("content").GetString().Should().Be("Say hello.");
    }

    [Fact]
    public async Task Facade_ChatResult_routes_to_the_source_and_reports_adapter_and_usage()
    {
        Server.Enqueue("POST", Profile.ChatPath, AiWireResponse.Json(
            ChatCompletionsWire.Completion(Profile.ChatModel, "Facade hello.", promptTokens: 9, completionTokens: 4)));
        await using var host = await StartHost();
        using var ambient = host.Enter();

        var result = await Ai.ChatResult("Say hello.", new ChatOptions { Source = Profile.ProviderId }, Ct);

        result.Text.Should().Be("Facade hello.");
        result.AdapterId.Should().Be(Profile.ProviderId);
        result.TokensIn.Should().Be(9);
        result.TokensOut.Should().Be(4);
        result.Model.Should().Be(Profile.ChatModel);

        var exchange = Server.Exchanges.Where(static e => e.Method == "POST").Should().ContainSingle().Which;
        exchange.Path.Should().Be(Profile.ChatPath);
        exchange.Header("Authorization").Should().Be($"Bearer {Profile.FakeKey}");
        exchange.RequireJson().GetProperty("model").GetString().Should().Be(Profile.ChatModel);
    }

    // ------------------------------------------------------------------------------------------------------------
    // Streaming
    // ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Stream_yields_ordered_deltas_skips_comments_and_stops_at_DONE()
    {
        var model = Profile.ChatModel;
        Server.Enqueue("POST", Profile.ChatPath, AiWireResponse.Sse(
        [
            AiWireSse.Event(null, ChatCompletionsWire.RoleChunk(model)),
            AiWireSse.Event(null, ChatCompletionsWire.DeltaChunk(model, "Hel")),
            AiWireSse.Comment("keep-alive"),
            AiWireSse.Event(null, ChatCompletionsWire.DeltaChunk(model, "lo")),
            AiWireSse.Event(null, ChatCompletionsWire.DeltaChunk(model, ", wire")),
            AiWireSse.Event(null, ChatCompletionsWire.StopChunk(model)),
            AiWireSse.Done(),
            AiWireSse.Event(null, ChatCompletionsWire.DeltaChunk(model, " after-done"))
        ]));
        var adapter = await CreateAdapter();

        var chunks = new List<AiChatChunk>();
        await foreach (var chunk in adapter.Stream(UserRequest("Stream a greeting."), Ct))
        {
            chunks.Add(chunk);
        }

        var deltas = chunks.Where(static c => !string.IsNullOrEmpty(c.DeltaText)).ToArray();
        deltas.Select(static c => c.DeltaText).Should().Equal("Hel", "lo", ", wire");
        chunks.Select(static c => c.Index).Should().BeInAscendingOrder().And.OnlyHaveUniqueItems();
        chunks.Should().OnlyContain(c => c.AdapterId == Profile.ProviderId && c.Model == model);

        var exchange = Sent.Should().ContainSingle().Which;
        exchange.Path.Should().Be(Profile.ChatPath);
        exchange.Header("Authorization").Should().Be($"Bearer {Profile.FakeKey}");
        exchange.RequireJson().GetProperty("stream").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task Stream_error_event_inside_a_200_stream_surfaces_as_the_shared_exception_after_earlier_deltas()
    {
        var model = Profile.ChatModel;
        Server.Enqueue("POST", Profile.ChatPath, AiWireResponse.Sse(
        [
            AiWireSse.Event(null, ChatCompletionsWire.RoleChunk(model)),
            AiWireSse.Event(null, ChatCompletionsWire.DeltaChunk(model, "partial")),
            AiWireSse.Event(null, Profile.StreamErrorPayload)
        ]));
        var adapter = await CreateAdapter();
        var received = new List<string>();

        var act = async () =>
        {
            await foreach (var chunk in adapter.Stream(UserRequest("Stream then fail."), Ct))
            {
                received.Add(chunk.DeltaText ?? "");
            }
        };

        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        received.Should().Equal("partial");
        failure.NodeId.Should().Be(AiFailure.NodeIdOf(Profile.ProviderId));
        failure.Kind.Should().Be(Profile.StreamErrorKind);
        failure.NativeCode.Should().Be(Profile.StreamErrorCode);
        failure.Message.Should().Contain(Profile.ProviderId).And.NotContain(Profile.FakeKey);
        Sent.Should().ContainSingle("a stream whose headers arrived is never resent");
        Clock.Delays.Should().BeEmpty();
    }

    [Fact]
    public async Task Facade_Ai_Stream_routes_by_source_and_yields_text_deltas()
    {
        var model = Profile.ChatModel;
        Server.Enqueue("POST", Profile.ChatPath, AiWireResponse.Sse(AiWireSse.OpenAi(
            ChatCompletionsWire.RoleChunk(model),
            ChatCompletionsWire.DeltaChunk(model, "Fa"),
            ChatCompletionsWire.DeltaChunk(model, "cade"),
            ChatCompletionsWire.StopChunk(model))));
        await using var host = await StartHost();
        using var ambient = host.Enter();

        var deltas = new List<string>();
        await foreach (var delta in Ai.Stream("Stream please.", new ChatOptions { Source = Profile.ProviderId }, Ct))
        {
            deltas.Add(delta);
        }

        deltas.Should().Equal("Fa", "cade");
        var exchange = Server.Exchanges.Where(static e => e.Method == "POST").Should().ContainSingle().Which;
        exchange.Path.Should().Be(Profile.ChatPath);
        exchange.RequireJson().GetProperty("stream").GetBoolean().Should().BeTrue();
    }

    // ------------------------------------------------------------------------------------------------------------
    // Tool-calling multi-turn loop through the real agent runner (non-streaming, D4)
    // ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Agent_tool_loop_sends_assistant_tool_calls_and_tool_result_then_returns_final_text()
    {
        var model = Profile.ChatModel;
        const string callId = "call_weather_1";
        Server.Enqueue("POST", Profile.ChatPath, AiWireResponse.Json(
            ChatCompletionsWire.ToolCall(model, callId, RecordingToolProvider.ToolName, """{"city":"Lisbon"}""")));
        Server.Enqueue("POST", Profile.ChatPath, AiWireResponse.Json(
            ChatCompletionsWire.Completion(model, "It is 21 C in Lisbon.", promptTokens: 60, completionTokens: 9)));
        var tools = new RecordingToolProvider();
        await using var host = await StartHost(services => services.AddSingleton<IAiToolProvider>(tools));
        using var ambient = host.Enter();
        using var route = Ai.Scope(Profile.ProviderId);

        var answer = await AiAgent.Run(typeof(WeatherAgent), "What is the weather in Lisbon?", null, Ct);

        answer.Should().Be("It is 21 C in Lisbon.");
        var call = tools.Calls.Should().ContainSingle().Which;
        call.Name.Should().Be(RecordingToolProvider.ToolName);
        JsonDocument.Parse(call.ArgumentsJson).RootElement.GetProperty("city").GetString().Should().Be("Lisbon");

        var turns = Server.Exchanges.Where(static e => e.Method == "POST").ToArray();
        turns.Should().HaveCount(2);
        turns.Should().OnlyContain(e => e.Path == Profile.ChatPath);

        // Turn 1: the function is declared in OpenAI tool form.
        var first = turns[0].RequireJson();
        var tool = first.GetProperty("tools").EnumerateArray().ToArray().Should().ContainSingle().Which;
        tool.GetProperty("type").GetString().Should().Be("function");
        tool.GetProperty("function").GetProperty("name").GetString().Should().Be(RecordingToolProvider.ToolName);
        tool.GetProperty("function").GetProperty("parameters").GetProperty("properties").GetProperty("city")
            .GetProperty("type").GetString().Should().Be("string");
        var firstMessages = first.GetProperty("messages").EnumerateArray().ToArray();
        firstMessages[^1].GetProperty("role").GetString().Should().Be("user");
        firstMessages[^1].GetProperty("content").GetString().Should().Be("What is the weather in Lisbon?");

        // Turn 2: the assistant tool_calls message, then the tool message answering the same tool_call_id.
        var messages = turns[1].RequireJson().GetProperty("messages").EnumerateArray().ToArray();
        var assistantIndex = Array.FindIndex(messages, static m =>
            m.GetProperty("role").GetString() == "assistant" && m.TryGetProperty("tool_calls", out _));
        var toolIndex = Array.FindIndex(messages, static m => m.GetProperty("role").GetString() == "tool");
        assistantIndex.Should().BeGreaterThanOrEqualTo(0);
        toolIndex.Should().BeGreaterThan(assistantIndex);

        var requestedCall = messages[assistantIndex].GetProperty("tool_calls").EnumerateArray().ToArray().Should().ContainSingle().Which;
        requestedCall.GetProperty("id").GetString().Should().Be(callId);
        requestedCall.GetProperty("type").GetString().Should().Be("function");
        requestedCall.GetProperty("function").GetProperty("name").GetString().Should().Be(RecordingToolProvider.ToolName);
        JsonDocument.Parse(requestedCall.GetProperty("function").GetProperty("arguments").GetString()!)
            .RootElement.GetProperty("city").GetString().Should().Be("Lisbon");

        var toolMessage = messages[toolIndex];
        toolMessage.GetProperty("tool_call_id").GetString().Should().Be(callId);
        JsonDocument.Parse(toolMessage.GetProperty("content").GetString()!)
            .RootElement.GetProperty("temperatureC").GetInt32().Should().Be(21);
    }

    // ------------------------------------------------------------------------------------------------------------
    // Structured output through Ai.Chat<T>
    // ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Chat_of_T_sends_the_dialects_structured_output_mechanism_and_parses_the_typed_result()
    {
        Server.Enqueue("POST", Profile.ChatPath, AiWireResponse.Json(
            ChatCompletionsWire.Completion(Profile.ChatModel, """{"city":"Lisbon","temperatureC":21}""", promptTokens: 30, completionTokens: 10)));
        await using var host = await StartHost();
        using var ambient = host.Enter();
        using var route = Ai.Scope(Profile.ProviderId);

        var forecast = await Ai.Chat<Forecast>("Forecast for Lisbon as JSON.", Ct);

        forecast.Should().Be(new Forecast("Lisbon", 21));
        var json = Server.Exchanges.Where(static e => e.Method == "POST").Should().ContainSingle().Which.RequireJson();
        var format = json.GetProperty("response_format");
        var messages = json.GetProperty("messages").EnumerateArray().ToArray();

        if (Profile.UsesStrictJsonSchema)
        {
            format.GetProperty("type").GetString().Should().Be("json_schema");
            var schemaSpec = format.GetProperty("json_schema");
            schemaSpec.GetProperty("name").GetString().Should().Be(nameof(Forecast));
            schemaSpec.GetProperty("strict").GetBoolean().Should().BeTrue();
            var schema = schemaSpec.GetProperty("schema");
            schema.GetProperty("properties").TryGetProperty("city", out _).Should().BeTrue();
            schema.GetProperty("properties").TryGetProperty("temperatureC", out _).Should().BeTrue();
            schema.GetProperty("additionalProperties").GetBoolean().Should().BeFalse();
            messages.Should().ContainSingle().Which.GetProperty("role").GetString().Should().Be("user");
        }
        else
        {
            // GLM documents response_format {type: text | json_object} only (docs.z.ai chat-completion).
            format.GetProperty("type").GetString().Should().Be("json_object");
            format.TryGetProperty("json_schema", out _).Should().BeFalse();
            messages.Should().HaveCount(2);
            messages[0].GetProperty("role").GetString().Should().Be("system");
            var instruction = messages[0].GetProperty("content").GetString();
            instruction.Should().StartWith("[output_schema]\nSchema name: Forecast\nRespond ONLY with valid JSON conforming to the following JSON Schema");
            instruction!.Split("[output_schema]", StringSplitOptions.None).Should().HaveCount(2, "the schema is instructed once");
            instruction.Should().Contain("\"city\"");
            instruction.Should().Contain("\"temperatureC\"");
            messages[1].GetProperty("role").GetString().Should().Be("user");
            messages[1].GetProperty("content").GetString().Should().Be("Forecast for Lisbon as JSON.");
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // Embeddings
    // ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Embed_posts_the_input_array_and_returns_vectors_aligned_with_inputs()
    {
        Server.Enqueue("POST", Profile.EmbeddingsPath, AiWireResponse.Json(ChatCompletionsWire.Embeddings(
            Profile.EmbeddingModel,
            [0.1f, 0.2f, 0.3f],
            [0.4f, 0.5f, 0.6f])));
        var adapter = (IEmbed)await CreateAdapter();

        var response = await adapter.Embed(new AiEmbeddingsRequest { Model = Profile.EmbeddingModel, Input = ["alpha", "beta"] }, Ct);

        response.Vectors.Should().HaveCount(2);
        response.Vectors[0].Should().Equal(0.1f, 0.2f, 0.3f);
        response.Vectors[1].Should().Equal(0.4f, 0.5f, 0.6f);
        response.Dimension.Should().Be(3);
        response.Model.Should().Be(Profile.EmbeddingModel);

        var exchange = Sent.Should().ContainSingle().Which;
        exchange.Method.Should().Be("POST");
        exchange.Path.Should().Be(Profile.EmbeddingsPath);
        exchange.Header("Authorization").Should().Be($"Bearer {Profile.FakeKey}");
        var json = exchange.RequireJson();
        json.GetProperty("model").GetString().Should().Be(Profile.EmbeddingModel);
        json.GetProperty("input").EnumerateArray().Select(static e => e.GetString()).Should().Equal("alpha", "beta");
    }

    // What the layer's wire owes every provider beyond the routes: embedding answers carry the input tokens the server
    // counted (RA17), an answer with no vector is a failure, never an empty success (RA4), and a listed model's entry
    // states the dialect's limits (RA10).

    [Fact]
    public async Task Embed_reports_the_input_tokens_the_server_counted()
    {
        Server.Enqueue("POST", Profile.EmbeddingsPath, AiWireResponse.Json(
            ChatCompletionsWire.Embeddings(Profile.EmbeddingModel, [0.1f, 0.2f])));
        var adapter = (IEmbed)await CreateAdapter();

        var response = await adapter.Embed(new AiEmbeddingsRequest { Model = Profile.EmbeddingModel, Input = ["alpha"] }, Ct);

        response.TokensIn.Should().Be(4, "the answer's usage.prompt_tokens is the call's input");
    }

    [Fact]
    public async Task Embed_answer_with_no_vector_fails_InvalidResponse()
    {
        Server.Enqueue("POST", Profile.EmbeddingsPath, AiWireResponse.Json(
            $$"""{"object":"list","data":[],"model":"{{Profile.EmbeddingModel}}"}"""));
        var adapter = (IEmbed)await CreateAdapter();

        var act = () => adapter.Embed(new AiEmbeddingsRequest { Model = Profile.EmbeddingModel, Input = ["alpha"] }, Ct);

        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        failure.Kind.Should().Be(AdapterFailureKind.InvalidResponse);
        failure.NodeId.Should().Be(AiFailure.NodeIdOf(Profile.ProviderId));
        Sent.Should().ContainSingle("an empty answer is not retried");
    }

    [Fact]
    public async Task Catalog_entries_state_the_dialects_limits()
    {
        // A provider that documents no model listing binds no catalog, and there is nothing to list.
        if (await CreateAdapter() is not IAiModelCatalog catalog) return;

        var models = await catalog.ListModels(Ct);

        models.Select(static m => m.Name).Should().Equal(Profile.ListedModels);
        models.Should().OnlyContain(m => m.AdapterId == Profile.ProviderId);
        models.Should().OnlyContain(static m => m.Limits != null && m.Limits.Constrains);
    }

    // ------------------------------------------------------------------------------------------------------------
    // Transient retry (429 / 503) and failure shape (401)
    // ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task RateLimited_429_with_Retry_After_is_retried_once_after_the_honoured_wait_through_the_host_client()
    {
        Server.Enqueue("POST", Profile.ChatPath, AiWireResponse.Json(429, Profile.RateLimitedBody).WithHeader("Retry-After", "7"));
        Server.Enqueue("POST", Profile.ChatPath, AiWireResponse.Json(
            ChatCompletionsWire.Completion(Profile.ChatModel, "After the wait.", promptTokens: 5, completionTokens: 3)));
        await using var host = await StartHost();
        using var ambient = host.Enter();

        var text = await Clock.Drive(Ai.Chat("Count to one.", new ChatOptions { Source = Profile.ProviderId }, Ct), Ct);

        text.Should().Be("After the wait.");
        var sends = Server.Exchanges.Where(static e => e.Method == "POST").ToArray();
        sends.Should().HaveCount(2);
        sends.Should().OnlyContain(e => e.Path == Profile.ChatPath);
        sends.Select(static e => e.Status).Should().Equal(429, 200);
        sends[1].Body.Should().Be(sends[0].Body, "the replayed request carries the same payload");
        // The host's nodes share the clock; only a timer the advance reached is recorded, so count the Retry-After wait.
        Clock.Delays.Count(static delay => delay == TimeSpan.FromSeconds(7)).Should().Be(1);
    }

    [Fact]
    public async Task RateLimited_exhaustion_surfaces_RateLimited_with_RetryAfter_and_the_attempt_count()
    {
        for (var i = 0; i < DefaultRetry.MaxAttempts; i++)
        {
            Server.Enqueue("POST", Profile.ChatPath, AiWireResponse.Json(429, Profile.RateLimitedBody).WithHeader("Retry-After", "1"));
        }

        var adapter = await CreateAdapter();

        var act = () => Clock.Drive(adapter.Chat(UserRequest("Count to one."), Ct), Ct);

        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        failure.NodeId.Should().Be(AiFailure.NodeIdOf(Profile.ProviderId));
        failure.Kind.Should().Be(AdapterFailureKind.RateLimited);
        failure.Message.Should().Contain("HTTP 429");
        failure.RetryAfter.Should().Be(TimeSpan.FromSeconds(1));
        failure.Message.Should().Contain($"sent the request {DefaultRetry.MaxAttempts} time(s)");
        failure.Kind.IsTransient().Should().BeTrue();
        failure.Message.Should().Contain("Koan:Ai:Retry");
        Sent.Should().HaveCount(DefaultRetry.MaxAttempts);
        Clock.Delays.Should().Equal(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task Overloaded_503_without_Retry_After_is_retried_after_the_base_backoff()
    {
        Server.Enqueue("POST", Profile.ChatPath, AiWireResponse.Status(503));
        Server.Enqueue("POST", Profile.ChatPath, AiWireResponse.Json(
            ChatCompletionsWire.Completion(Profile.ChatModel, "Recovered.", promptTokens: 5, completionTokens: 2)));
        var adapter = await CreateAdapter();

        var response = await Clock.Drive(adapter.Chat(UserRequest("Are you there?"), Ct), Ct);

        response.Text.Should().Be("Recovered.");
        Sent.Select(static e => e.Status).Should().Equal(503, 200);
        Clock.Delays.Should().Equal(TimeSpan.FromMilliseconds(DefaultRetry.BaseDelayMilliseconds));
    }

    [Fact]
    public async Task Unauthorized_401_surfaces_Unauthenticated_naming_the_key_variable_without_echoing_the_key()
    {
        Server.Enqueue("POST", Profile.ChatPath, AiWireResponse.Json(401, Profile.UnauthorizedBodyEchoing(Profile.FakeKey)));
        var adapter = await CreateAdapter();

        var act = () => Clock.Drive(adapter.Chat(UserRequest("Hello?"), Ct), Ct);

        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        failure.NodeId.Should().Be(AiFailure.NodeIdOf(Profile.ProviderId));
        failure.Kind.Should().Be(AdapterFailureKind.Unauthenticated);
        failure.Message.Should().Contain("HTTP 401");
        failure.NativeCode.Should().Be(Profile.UnauthorizedCode);
        failure.Message.Should().Contain(Profile.KeyVariable);
        failure.Message.Should().NotContain(Profile.FakeKey);
        failure.ToString().Should().NotContain(Profile.FakeKey);
        failure.Message.Should().NotContain(Profile.FakeKey);
        Sent.Should().ContainSingle("401 is never retried");
        Clock.Delays.Should().BeEmpty();
    }

    // ------------------------------------------------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>The requests the adapter sent (the host's catalog and probe reads are GETs).</summary>
    protected IReadOnlyList<AiWireExchange> Sent => Server.Exchanges.Where(static e => e.Method == "POST").ToArray();

    /// <summary>The node's adapter from a started host, once the node is ready.</summary>
    protected async Task<IChatStream> CreateAdapter()
    {
        var host = await StartHost();
        _hosts.Add(host);
        var node = host.Get<AdapterGraph>().Node(AiSourceSlot.NodeId(Profile.ProviderId));
        await node.Ready(Ct);
        return node.Capabilities.Get<IChatStream>()
            ?? throw new InvalidOperationException($"The node of '{Profile.ProviderId}' binds no IChatStream.");
    }

    protected Task<AiWireHost> StartHost() => StartHost(configure: null);

    protected Task<AiWireHost> StartHost(Action<IServiceCollection>? configure)
    {
        var settings = Profile.HostSettings(Server);
        settings["Koan:Ai:Retry:MaxAttempts"] = "3";
        settings["Koan:Ai:Retry:BaseDelayMilliseconds"] = "250";
        if (Profile.ModelsPath is { } modelsPath)
        {
            // Startup validation reads the source's model listing once; it answers every default model.
            var listing = "{\"object\":\"list\",\"data\":["
                + string.Join(",", Profile.ListedModels.Select(static id => $"{{\"id\":\"{id}\",\"object\":\"model\"}}"))
                + "]}";
            Server.Handle(
                exchange => exchange.Method == "GET" && exchange.Path == modelsPath,
                _ => AiWireResponse.Json(listing));
        }

        if (Profile.ProbePath is { } probePath)
        {
            Server.Handle(
                exchange => exchange.Method == "GET" && exchange.Path == probePath,
                _ => AiWireResponse.Json("""{"status":"ok"}"""));
        }

        return AiWireHost.Start(
            settings,
            AiWireHost.DefaultEnvironment,
            services =>
            {
                // The module's client resolves the host clock (each adapter binds its AdapterHttp to it).
                services.AddSingleton<TimeProvider>(Clock);
                configure?.Invoke(services);
            },
            Ct);
    }

    private AiChatRequest UserRequest(string text) => new()
    {
        Model = Profile.ChatModel,
        Messages = [new AiMessage("user", text)]
    };
}
