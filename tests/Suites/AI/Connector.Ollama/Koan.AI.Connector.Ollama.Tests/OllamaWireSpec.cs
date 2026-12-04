using System.Text.Json;
using Koan.AI.Catalog;
using Koan.AI.Connectors.Testing;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;
using Koan.Core.Failures;
using Koan.Core.Nodes;

namespace Koan.AI.Connector.Ollama.Tests;

/// <summary>
/// Ollama's native wire through a real <c>AddKoan()</c> host on a loopback server: what the adapter sends to
/// <c>api/chat</c> and <c>api/embed</c>, what it reads back, what it refuses before sending, and the source's model
/// pull at its provision step. The capability specs run in <see cref="OllamaConformance"/>.
/// </summary>
public sealed class OllamaWireSpec
{
    private const string Model = "phi3";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Chat_posts_the_native_chat_request_with_roles_and_reads_the_answer_and_its_counts()
    {
        await using var server = await Server();
        server.Handle(static e => e.Path == "/api/chat", _ => AiWireResponse.Json(
            """{"model":"phi3","message":{"role":"assistant","content":"Done"},"done":true,"done_reason":"stop","prompt_eval_count":12,"eval_count":3}"""));
        await using var host = await Start(server);

        var response = await host.Get<OllamaAdapter>().Chat(new AiChatRequest
        {
            Model = Model,
            Messages = [new AiMessage("system", "Be brief."), new AiMessage("user", "Ping")]
        }, Ct);

        response.Text.Should().Be("Done");
        response.Finish.Should().Be(AiFinishReason.Stop);
        response.NativeFinish.Should().Be("stop");
        response.TokensIn.Should().Be(12);
        response.TokensOut.Should().Be(3);
        var sent = Chats(server).Should().ContainSingle().Subject;
        sent.GetProperty("model").GetString().Should().Be(Model);
        sent.GetProperty("stream").GetBoolean().Should().BeFalse();
        sent.GetProperty("messages").EnumerateArray().Select(static m => m.GetProperty("role").GetString())
            .Should().Equal("system", "user");
        server.Exchanges.Should().NotContain(static e => e.Path == "/api/generate", "chat always rides api/chat");
    }

    [Fact]
    public async Task Tools_ride_the_chat_request_and_a_call_in_the_string_form_older_servers_send_reads_as_arguments()
    {
        await using var server = await Server();
        server.Handle(static e => e.Path == "/api/chat", _ => AiWireResponse.Json(
            """{"model":"phi3","message":{"role":"assistant","content":"","tool_calls":[{"function":{"name":"product_search","arguments":"{\"query\":\"lamp\"}"}}]},"done":true,"done_reason":"stop"}"""));
        await using var host = await Start(server);

        var response = await host.Get<OllamaAdapter>().Chat(new AiChatRequest
        {
            Model = Model,
            Messages = [new AiMessage("user", "Need lighting.")],
            Tools = [new AiToolDefinition("product_search", "Find products",
                """{"type":"object","properties":{"query":{"type":"string"}}}""")]
        }, Ct);

        response.Finish.Should().Be(AiFinishReason.ToolCalls, "Ollama says stop; the tool calls decide the finish");
        response.ToolCalls.Should().ContainSingle().Which.ArgumentsJson.Should().Be("""{"query":"lamp"}""");
        var tool = Chats(server).Single().GetProperty("tools")[0];
        tool.GetProperty("type").GetString().Should().Be("function");
        tool.GetProperty("function").GetProperty("parameters").GetProperty("type").GetString().Should().Be("object");
    }

    [Fact]
    public async Task A_refused_chat_with_tools_fails_and_is_not_sent_again_as_a_flat_prompt()
    {
        await using var server = await Server();
        server.Handle(static e => e.Path == "/api/chat",
            _ => AiWireResponse.Json(400, """{"error":"registry.ollama.ai/library/phi3 does not support tools"}"""));
        await using var host = await Start(server);

        var call = () => host.Get<OllamaAdapter>().Chat(new AiChatRequest
        {
            Model = Model,
            Messages = [new AiMessage("user", "Need lighting.")],
            Tools = [new AiToolDefinition("product_search", "Find products", "{}")]
        }, Ct);

        var failure = (await call.Should().ThrowAsync<AdapterFailureException>()).Which;
        failure.Kind.Should().Be(AdapterFailureKind.InvalidRequest);
        failure.Message.Should().Contain("does not support tools");
        server.Exchanges.Where(static e => e.Method == "POST").Select(static e => e.Path).Should().Equal("/api/chat");
    }

    [Fact]
    public async Task A_missing_model_is_not_found_and_a_full_queue_is_overloaded()
    {
        await using var server = await Server();
        var statuses = new Queue<int>([404, 503, 503, 503]);
        server.Handle(static e => e.Path == "/api/chat",
            _ => AiWireResponse.Json(statuses.Dequeue(), """{"error":"model 'phi4' not found, try pulling it first"}"""));
        await using var host = await Start(server, retry: false);
        var adapter = host.Get<OllamaAdapter>();
        var request = new AiChatRequest { Model = "phi4", Messages = [new AiMessage("user", "Hi")] };

        (await ((Func<Task>)(() => adapter.Chat(request, Ct))).Should().ThrowAsync<AdapterFailureException>())
            .Which.Kind.Should().Be(AdapterFailureKind.NotFound);
        (await ((Func<Task>)(() => adapter.Chat(request, Ct))).Should().ThrowAsync<AdapterFailureException>())
            .Which.Kind.Should().Be(AdapterFailureKind.Overloaded);
    }

    [Fact]
    public async Task A_native_stream_error_fails_at_its_line_without_classifying_its_message_as_a_code()
    {
        await using var server = await Server();
        server.Handle(static e => e.Path == "/api/chat", _ => AiWireResponse.Text(
            200, "{\"error\":\"model pull failed: private detail\"}\n", "application/x-ndjson"));
        await using var host = await Start(server, retry: false);

        var act = async () => await host.Get<OllamaAdapter>().Stream(new AiChatRequest
        {
            Model = Model,
            Messages = [new AiMessage("user", "Hi")]
        }, Ct).ToListAsync(Ct);

        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        failure.NodeId.Should().Be("ai:ollama");
        failure.Kind.Should().Be(AdapterFailureKind.Unknown);
        failure.Message.Should().Contain("private detail");
        server.Exchanges.Should().ContainSingle(static exchange => exchange.Method == "POST" && exchange.Path == "/api/chat" && exchange.Status == 200);
    }

    [Fact]
    public async Task Prompt_options_and_vendor_options_go_under_options_by_their_ollama_names_and_format_and_think_ride_on_top()
    {
        await using var server = await Server();
        server.Handle(static e => e.Path == "/api/chat", _ => AiWireResponse.Json(OllamaConformance.Line("{}", done: "stop")));
        await using var host = await Start(server);

        using var schema = JsonDocument.Parse("""{"type":"object","properties":{"a":{"type":"string"}}}""");
        await host.Get<OllamaAdapter>().Chat(new AiChatRequest
        {
            Model = Model,
            Messages = [new AiMessage("user", "Go")],
            Options = new AiPromptOptions
            {
                Temperature = 0.2,
                Seed = 7,
                Think = false,
                ResponseSchema = schema.RootElement.Clone(),
                VendorOptions = new Dictionary<string, JsonElement>
                {
                    ["max_tokens"] = JsonDocument.Parse("64").RootElement.Clone(),
                    ["num_ctx"] = JsonDocument.Parse("8192").RootElement.Clone(),
                    ["seed"] = JsonDocument.Parse("null").RootElement.Clone()
                }
            }
        }, Ct);
        await host.Get<OllamaAdapter>().Chat(new AiChatRequest
        {
            Model = Model,
            Messages = [new AiMessage("user", "Go")],
            Options = new AiPromptOptions { ResponseFormat = "json_object" }
        }, Ct);

        var sent = Chats(server);
        var options = sent[0].GetProperty("options");
        options.GetProperty("temperature").GetDouble().Should().Be(0.2);
        options.GetProperty("num_predict").GetInt32().Should().Be(64, "max_tokens is Ollama's num_predict");
        options.GetProperty("num_ctx").GetInt32().Should().Be(8192);
        options.TryGetProperty("seed", out _).Should().BeFalse("a null vendor option removes the setting");
        sent[0].GetProperty("think").GetBoolean().Should().BeFalse();
        sent[0].GetProperty("format").GetProperty("type").GetString().Should().Be("object");
        sent[1].GetProperty("format").GetString().Should().Be("json", "Ollama's JSON mode is format: json");
    }

    [Fact]
    public async Task A_vendor_option_naming_the_model_is_refused_and_nothing_is_sent()
    {
        await using var server = await Server();
        await using var host = await Start(server);

        var call = () => host.Get<OllamaAdapter>().Chat(new AiChatRequest
        {
            Model = Model,
            Messages = [new AiMessage("user", "Go")],
            Options = new AiPromptOptions
            {
                VendorOptions = new Dictionary<string, JsonElement> { ["model"] = JsonDocument.Parse("\"other\"").RootElement.Clone() }
            }
        }, Ct);

        (await call.Should().ThrowAsync<AdapterFailureException>()).Which.Kind.Should().Be(AdapterFailureKind.InvalidRequest);
        Chats(server).Should().BeEmpty();
    }

    [Fact]
    public async Task Image_bytes_ride_the_message_as_base64_and_a_linked_image_is_refused_before_sending()
    {
        await using var server = await Server();
        server.Handle(static e => e.Path == "/api/chat", _ => AiWireResponse.Json(OllamaConformance.Line("A dot.", done: "stop")));
        await using var host = await Start(server);
        var adapter = host.Get<OllamaAdapter>();
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

        await adapter.Chat(new AiChatRequest
        {
            Model = Model,
            Messages = [new AiMessage("user", "Describe.")
            {
                Parts = [new AiMessagePart { Type = "text", Text = "Describe." }, new AiMessagePart { Type = "image", Data = png }]
            }]
        }, Ct);
        var linked = () => adapter.Chat(new AiChatRequest
        {
            Model = Model,
            Messages = [new AiMessage("user", "Describe.")
            {
                Parts = [new AiMessagePart { Type = "image", Data = "https://example.com/dot.png" }]
            }]
        }, Ct);

        var message = Chats(server).Single().GetProperty("messages")[0];
        message.GetProperty("content").GetString().Should().Be("Describe.");
        message.GetProperty("images")[0].GetString().Should().Be(Convert.ToBase64String(png));
        (await linked.Should().ThrowAsync<AdapterFailureException>()).Which.Kind.Should().Be(AdapterFailureKind.InvalidRequest);
        Chats(server).Should().HaveCount(1);
    }

    [Fact]
    public async Task An_embedding_batch_is_split_by_the_layer_at_max_batch_one_and_each_answer_counts_its_input_tokens()
    {
        await using var server = await Server();
        var call = 0;
        server.Handle(static e => e.Path == "/api/embed", _ => AiWireResponse.Json(++call == 1
            ? """{"model":"phi3","embeddings":[[1.0,0.0,0.5]],"prompt_eval_count":2}"""
            : """{"model":"phi3","embeddings":[[0.1,0.2,0.3]],"prompt_eval_count":3}"""));
        await using var host = await Start(server);
        await Settled(host);
        using var scope = host.Enter();

        var traced = await Ai.Traced(() => Ai.Embed(new AiEmbeddingsRequest { Input = ["first", "second"] }, Ct));

        traced.Value.Vectors.Should().HaveCount(2);
        traced.Value.Vectors[0].Should().Equal(1f, 0f, 0.5f);
        traced.Value.Vectors[1].Should().Equal(0.1f, 0.2f, 0.3f);
        var sent = server.Exchanges.Where(static e => e.Path == "/api/embed").Select(static e => e.RequireJson()).ToList();
        sent.Select(static body => body.GetProperty("input").EnumerateArray().Single().GetString()).Should().Equal("first", "second");
        sent.Should().AllSatisfy(static body => body.GetProperty("model").GetString().Should().Be(Model));
        traced.Receipt.Steps.Where(static step => step.Kind == "Embed").Select(static step => step.TokensIn).Should().Equal(2, 3);
    }

    [Fact]
    public async Task An_answer_without_an_embedding_is_an_invalid_response()
    {
        await using var server = await Server();
        server.Handle(static e => e.Path == "/api/embed", _ => AiWireResponse.Json("""{"model":"phi3","embeddings":[]}"""));
        await using var host = await Start(server);

        var call = () => host.Get<OllamaAdapter>().Embed(new AiEmbeddingsRequest { Model = Model, Input = ["text"] }, Ct);

        (await call.Should().ThrowAsync<AdapterFailureException>()).Which.Kind.Should().Be(AdapterFailureKind.InvalidResponse);
    }

    [Fact]
    public async Task The_catalog_lists_the_installed_models_each_stating_its_limits()
    {
        await using var server = await Server();
        await using var host = await Start(server);

        var node = await Settled(host);

        var snapshot = AiSourceSlot.Of(node)!.Catalog.Last!;
        snapshot.Authoritative.Should().BeTrue();
        var entry = snapshot.Find(Model)!;
        entry.Limits.Should().NotBeNull();
        entry.Limits!.MaxBatch.Should().Be(1);
        entry.Limits.Sees.Should().BeTrue();
        entry.Limits.CallsTools.Should().BeTrue();
    }

    [Fact]
    public async Task An_untagged_model_name_resolves_to_the_listed_latest_tag()
    {
        await using var server = await AiWireServer.Start(Ct);
        server.Handle(static e => e.Path == "/api/tags", _ => AiWireResponse.Json("""{"models":[{"name":"phi3:latest"}]}"""));
        server.Handle(static e => e.Path == "/api/chat", _ => AiWireResponse.Json(
            """{"model":"phi3:latest","message":{"role":"assistant","content":"resolved"},"done":true,"done_reason":"stop"}"""));
        await using var host = await Start(server);
        using var scope = host.Enter();

        (await Ai.Chat("hello", new ChatOptions { Model = Model }, Ct)).Should().Be("resolved");

        AiSourceSlot.Of(host.Get<AdapterGraph>(), "ollama")!.Catalog.Last!.Find(Model)!.Name.Should().Be("phi3:latest");
        server.Exchanges.Should().NotContain(static e => e.Path == "/api/pull");
        Chats(server).Should().ContainSingle().Which.GetProperty("model").GetString().Should().Be(Model);
    }

    [Fact]
    public async Task A_default_model_the_server_does_not_list_is_pulled_at_the_provision_step()
    {
        await using var server = await AiWireServer.Start(Ct);
        var pulled = false;
        server.Handle(static e => e.Path == "/api/tags", _ => AiWireResponse.Json(pulled
            ? """{"models":[{"name":"phi3","model":"phi3"}]}"""
            : """{"models":[]}"""));
        server.Handle(static e => e.Path == "/api/pull", _ =>
        {
            pulled = true;
            return AiWireResponse.Json("""{"status":"success"}""");
        });
        await using var host = await Start(server);

        var node = await Settled(host);

        node.Status.State.Should().Be(NodeState.Ready);
        node.Status.Message.Should().Contain("installed its default model 'phi3'");
        var pull = server.Exchanges.Should().ContainSingle(static e => e.Path == "/api/pull").Subject.RequireJson();
        pull.GetProperty("model").GetString().Should().Be(Model);
        pull.GetProperty("stream").GetBoolean().Should().BeFalse();
        AiSourceSlot.Of(node)!.Catalog.Last!.Find(Model).Should().NotBeNull("the catalog is read again after the pull");
    }

    [Fact]
    public async Task In_production_a_missing_default_model_is_not_pulled_and_the_source_serves_degraded_saying_why()
    {
        await using var server = await AiWireServer.Start(Ct);
        server.Handle(static e => e.Path == "/api/tags", _ => AiWireResponse.Json("""{"models":[]}"""));
        await using var host = await Start(server, environment: "Production");

        var node = await Settled(host);

        node.Status.State.Should().Be(NodeState.Degraded);
        node.Status.Reason.Should().Be(AdapterReason.MissingDependency);
        node.Status.Message.Should().Contain("'phi3'");
        node.Status.Correction.Should().Contain("Koan:AllowMagicInProduction");
        server.Exchanges.Should().NotContain(static e => e.Path == "/api/pull");
    }

    [Fact]
    public async Task A_pull_the_server_refuses_leaves_the_source_degraded_and_serving()
    {
        await using var server = await AiWireServer.Start(Ct);
        server.Handle(static e => e.Path == "/api/tags", _ => AiWireResponse.Json("""{"models":[]}"""));
        server.Handle(static e => e.Path == "/api/pull", _ => AiWireResponse.Json("""{"error":"pull model manifest: file does not exist"}"""));
        await using var host = await Start(server);

        var node = await Settled(host);

        node.Status.State.Should().Be(NodeState.Degraded);
        node.Status.Serves.Should().BeTrue();
        node.Status.Message.Should().Contain("could not install its default model 'phi3'").And.Contain("file does not exist");
    }

    // A loopback Ollama whose listing names the default model.
    private static async Task<AiWireServer> Server()
    {
        var server = await AiWireServer.Start(Ct);
        server.Handle(static e => e.Path == "/api/tags", _ => AiWireResponse.Json("""{"models":[{"name":"phi3","model":"phi3"}]}"""));
        return server;
    }

    private static Task<AiWireHost> Start(AiWireServer server, string environment = AiWireHost.DefaultEnvironment, bool retry = true)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Koan:Ai:Ollama:Endpoints:0"] = server.BaseUrl,
            ["Koan:Ai:Ollama:DefaultModel"] = Model,
            ["Koan:Providers:Ai"] = "ollama"
        };
        if (!retry) settings["Koan:Ai:Retry:Enabled"] = "false";
        return AiWireHost.Start(settings, environment, configureServices: null, Ct);
    }

    // The source's node once it has run; a node that does not serve keeps its verdict.
    private static async Task<AdapterNode> Settled(AiWireHost host)
    {
        var node = host.Get<AdapterGraph>().Node("ai:ollama");
        try
        {
            await node.Ready(Ct);
        }
        catch (Exception) when (!Ct.IsCancellationRequested)
        {
        }

        return node;
    }

    private static List<JsonElement> Chats(AiWireServer server)
        => server.Exchanges.Where(static e => e.Method == "POST" && e.Path == "/api/chat").Select(static e => e.RequireJson()).ToList();
}
