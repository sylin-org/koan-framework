using System.Text.Json;
using Koan.AI.Catalog;
using Koan.AI.Connectors.Testing;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.AI.Connector.ComfyUi.Tests;

public sealed class ComfyUiWorkflowSpec
{
    private const string Prompt = "/prompt";
    private const string History = "/history/job";
    private const string View = "/view";
    private const string Upload = "/upload/image";
    private const string Pending = "{}";
    private const string Completed = """
        {"job":{"status":{"status_str":"success","completed":true},"outputs":{
            "9":{"images":[{"filename":"result photo.webp","subfolder":"sub/dir","type":"output"}]}
        }}}
        """;
    private const string Webp = "RIFF0000WEBP-wire";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Imagine_and_edit_each_follow_the_native_workflow_through_the_facade()
    {
        await using var server = await AiWireServer.Start(Ct);
        server.Handle(static request => request is { Method: "POST", Path: Prompt }, static _ => Accepted());
        server.Handle(static request => request is { Method: "GET", Path: History }, static _ => AiWireResponse.Json(Completed));
        server.Handle(static request => request is { Method: "GET", Path: View }, static _ => AiWireResponse.Text(200, Webp, "image/webp"));
        server.Enqueue("POST", Upload, AiWireResponse.Json("""{"name":"server renamed.webp","subfolder":"","type":"input"}"""));

        await using var host = await Start(server, useConnectionString: true);
        using var scope = host.Enter();
        var slot = AiSourceSlot.Of(host.Get<AdapterGraph>(), "comfyui");
        slot.Should().NotBeNull();
        slot!.Binding.Get<IImagine>().Should().NotBeNull();
        slot.Binding.Get<IEdit>().Should().NotBeNull();
        slot.Binding.Get<IChat>().Should().BeNull();

        const string text = "Isometric castle with \"quotes\", {{NEGATIVE}} and new\nlines.";
        var imagined = await Ai.ImagineResult(text, new ImagineOptions { Width = 512, Height = 640, Steps = 12, Seed = 42 }, Ct);
        var edited = await Ai.EditResult("RIFF0000WEBP-source"u8.ToArray(), "Add snow", new EditOptions { Strength = 0.6 }, Ct);

        imagined.Image.Should().Equal("RIFF0000WEBP-wire"u8.ToArray());
        imagined.Model.Should().Be(ComfyUiWire.DefaultModel);
        imagined.Format.Should().Be(ImageFormat.WebP);
        imagined.Seed.Should().Be(42);
        edited.Image.Should().Equal(imagined.Image);
        edited.Format.Should().Be(ImageFormat.WebP);
        edited.Model.Should().Be(ComfyUiWire.DefaultModel);
        var exchanges = WorkflowRequests(server);
        exchanges.Select(request => $"{request.Method} {request.Path}").Should()
            .Equal("POST /prompt", "GET /history/job", "GET /view",
                "POST /upload/image", "POST /prompt", "GET /history/job", "GET /view");

        var txt = exchanges[0].RequireJson().GetProperty("prompt");
        Inputs(txt, "6").GetProperty("text").GetString().Should().Be(text);
        Inputs(txt, "5").GetProperty("width").GetInt32().Should().Be(512);
        Inputs(txt, "5").GetProperty("height").GetInt32().Should().Be(640);
        Inputs(txt, "3").GetProperty("steps").GetInt32().Should().Be(12);

        exchanges[3].Header("Content-Type").Should().StartWith("multipart/form-data");
        exchanges[3].Body.Should().Contain("name=image").And.Contain("filename=koan_input.webp");
        var img = exchanges[4].RequireJson().GetProperty("prompt");
        Inputs(img, "1").GetProperty("image").GetString().Should().Be("server renamed.webp");
        Inputs(img, "6").GetProperty("text").GetString().Should().Be("Add snow");
        Inputs(img, "3").GetProperty("denoise").GetDouble().Should().Be(0.6);
        exchanges[2].Query.Should().Be("?filename=result%20photo.webp&subfolder=sub%2Fdir&type=output");
        server.UnmatchedExchanges.Should().BeEmpty();
    }

    [Fact]
    public async Task A_custom_workflow_can_use_no_checkpoint()
    {
        await using var server = await AiWireServer.Start(Ct);
        server.Enqueue("POST", Prompt, Accepted());
        server.Enqueue("GET", History, AiWireResponse.Json(Completed));
        server.Enqueue("GET", View, AiWireResponse.Text(200, Webp, "image/webp"));
        await using var host = await Start(server, defaultModel: "");
        using var scope = host.Enter();
        const string workflow = """
            {
                "1": {"class_type":"LoadImage","inputs":{"image":"ready.webp"}},
                "2": {"class_type":"SaveImage","inputs":{"images":["1",0],"filename_prefix":"{{PROMPT}}"}}
            }
            """;

        var answer = await Ai.ImagineResult("custom", new ImagineOptions
        {
            VendorOptions = new Dictionary<string, object> { ["workflow"] = workflow }
        }, Ct);

        answer.Model.Should().BeNull();
        var submitted = WorkflowRequests(server)[0].RequireJson().GetProperty("prompt");
        Inputs(submitted, "2").GetProperty("filename_prefix").GetString().Should().Be("custom");
    }

    [Fact]
    public async Task Pending_history_waits_on_the_host_clock_before_polling_again()
    {
        await using var server = await AiWireServer.Start(Ct);
        var firstPoll = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        server.Enqueue("POST", Prompt, Accepted());
        server.Handle(static request => request is { Method: "GET", Path: History }, _ =>
        {
            if (firstPoll.TrySetResult()) return AiWireResponse.Json(Pending);
            return AiWireResponse.Json(Completed);
        });
        server.Enqueue("GET", View, AiWireResponse.Text(200, Webp, "image/webp"));
        var clock = new WaitRecordingClock();
        await using var host = await Start(server, clock);
        using var scope = host.Enter();
        var call = Ai.Imagine("castle", Ct);

        await firstPoll.Task.WaitAsync(Ct);
        call.IsCompleted.Should().BeFalse();
        await clock.Drive(call, Ct);

        WorkflowRequests(server).Select(static request => request.Path).Should().Equal(Prompt, History, History, View);
        clock.Delays.Should().Contain(TimeSpan.FromMilliseconds(250));
    }

    [Theory]
    [InlineData("""{"job":{"status":{"status_str":"success","completed":true},"outputs":{}}}""",
        AdapterFailureKind.InvalidResponse)]
    [InlineData("""{"job":{"status":{"status_str":"error","completed":false}}}""", AdapterFailureKind.Unknown)]
    [InlineData("not json", AdapterFailureKind.InvalidResponse)]
    public async Task Terminal_and_malformed_history_fail_without_polling_again(string history, AdapterFailureKind kind)
    {
        await using var server = await AiWireServer.Start(Ct);
        server.Enqueue("POST", Prompt, Accepted());
        server.Enqueue("GET", History, AiWireResponse.Json(history));
        await using var host = await Start(server);
        using var scope = host.Enter();

        var failure = await Assert.ThrowsAsync<AdapterFailureException>(() => Ai.Imagine("castle", Ct));

        failure.Kind.Should().Be(kind);
        failure.RetrySafe.Should().BeFalse();
        failure.NodeId.Should().Be("ai:comfyui");
        WorkflowRequests(server).Select(static request => request.Path).Should().Equal(Prompt, History);
    }

    [Fact]
    public async Task An_empty_download_fails_without_resubmitting_the_job()
    {
        await using var server = await AiWireServer.Start(Ct);
        server.Enqueue("POST", Prompt, Accepted());
        server.Enqueue("GET", History, AiWireResponse.Json(Completed));
        server.Enqueue("GET", View, AiWireResponse.Status(200));
        await using var host = await Start(server);
        using var scope = host.Enter();

        var failure = await Assert.ThrowsAsync<AdapterFailureException>(() => Ai.Imagine("castle", Ct));

        failure.Kind.Should().Be(AdapterFailureKind.InvalidResponse);
        WorkflowRequests(server).Select(static request => request.Path).Should().Equal(Prompt, History, View);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Outstanding_job_respects_the_deadline_and_propagates_caller_cancellation(bool cancel)
    {
        await using var server = await AiWireServer.Start(Ct);
        var firstPoll = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        server.Enqueue("POST", Prompt, Accepted());
        server.Handle(static request => request is { Method: "GET", Path: History }, _ =>
        {
            firstPoll.TrySetResult();
            return AiWireResponse.Json(Pending);
        });
        var clock = new WaitRecordingClock();
        await using var host = await Start(server, clock, timeoutSeconds: 3);
        using var scope = host.Enter();
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var call = Ai.Imagine("castle", caller.Token);
        await firstPoll.Task.WaitAsync(Ct);

        if (cancel)
        {
            await caller.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        }
        else
        {
            await clock.AdvanceUntil(() => call.IsCompleted, WaitRecordingClock.Step, TimeSpan.FromSeconds(5), Ct);
            var failure = await Assert.ThrowsAsync<AdapterFailureException>(() => call);
            failure.Kind.Should().Be(AdapterFailureKind.Timeout);
            failure.RetrySafe.Should().BeFalse();
            failure.NodeId.Should().Be("ai:comfyui");
            clock.Delays.Should().Contain(TimeSpan.FromSeconds(3));
        }

        WorkflowRequests(server).Count(static request => request.Path == Prompt).Should().Be(1);
        WorkflowRequests(server).Should().NotContain(static request => request.Path == View);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Submission_and_upload_are_never_retried_on_a_transient_http_failure(bool edit)
    {
        await using var server = await AiWireServer.Start(Ct);
        var path = edit ? Upload : Prompt;
        server.Enqueue("POST", path, AiWireResponse.Text(503, "service unavailable", "text/plain"));
        await using var host = await Start(server, retries: true);
        using var scope = host.Enter();

        var failure = await Assert.ThrowsAsync<AdapterFailureException>(() => edit
            ? Ai.Edit("RIFF0000WEBP-source"u8.ToArray(), "Add snow", Ct)
            : Ai.Imagine("castle", Ct));

        failure.Kind.Should().Be(AdapterFailureKind.Overloaded);
        failure.RetrySafe.Should().BeFalse();
        WorkflowRequests(server).Select(static request => request.Path).Should().Equal(path);
        server.UnmatchedExchanges.Should().BeEmpty();
    }

    [Fact]
    public async Task History_http_failure_uses_the_shared_read_retry_policy()
    {
        await using var server = await AiWireServer.Start(Ct);
        server.Enqueue("POST", Prompt, Accepted());
        server.Enqueue("GET", History, AiWireResponse.Status(503));
        server.Enqueue("GET", History, AiWireResponse.Json(Completed));
        server.Enqueue("GET", View, AiWireResponse.Text(200, Webp, "image/webp"));
        var clock = new WaitRecordingClock();
        await using var host = await Start(server, clock, retries: true);
        using var scope = host.Enter();

        (await clock.Drive(Ai.Imagine("castle", Ct), Ct)).Should().Equal("RIFF0000WEBP-wire"u8.ToArray());
        WorkflowRequests(server).Select(static request => request.Path).Should().Equal(Prompt, History, History, View);
        clock.Delays.Should().Contain(TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public async Task A_malformed_checkpoint_response_never_becomes_an_empty_authoritative_catalog()
    {
        await using var server = await AiWireServer.Start(Ct);
        server.Enqueue("GET", ComfyUiWire.Checkpoints, AiWireResponse.Json("{}"));
        await using var host = await Start(server);
        var slot = AiSourceSlot.Of(host.Get<AdapterGraph>(), "comfyui")!;

        await slot.Node.Ready(Ct);

        slot.Node.Status.State.Should().Be(NodeState.Degraded);
        slot.Catalog.Last.Should().BeNull();
    }

    [Fact]
    public async Task Unsupported_workflow_override_fails_with_InvalidRequest_and_receipt_reports_no_usage()
    {
        await using var server = await AiWireServer.Start(Ct);
        server.Enqueue("POST", Prompt, Accepted());
        server.Enqueue("GET", History, AiWireResponse.Json(Completed));
        server.Enqueue("GET", View, AiWireResponse.Text(200, Webp, "image/webp"));
        await using var host = await Start(server);
        using var scope = host.Enter();

        var invalid = await Assert.ThrowsAsync<AdapterFailureException>(() => Ai.Imagine("castle", new ImagineOptions
        {
            VendorOptions = new Dictionary<string, object> { ["workflow"] = 42 }
        }, Ct));
        invalid.Kind.Should().Be(AdapterFailureKind.InvalidRequest);
        invalid.NativeCode.Should().Be("invalid_workflow");
        invalid.NodeId.Should().Be("ai:comfyui");
        invalid.RetrySafe.Should().BeFalse();

        var traced = await Ai.Traced(() => Ai.ImagineResult("castle", ct: Ct));
        traced.Receipt.Steps.Should().ContainSingle().Which.UsageReported.Should().BeFalse();
    }

    private static JsonElement Inputs(JsonElement workflow, string node)
        => workflow.GetProperty(node).GetProperty("inputs");

    private static AiWireResponse Accepted() => AiWireResponse.Json("""{"prompt_id":"job"}""");

    private static AiWireExchange[] WorkflowRequests(AiWireServer server)
        => server.Exchanges.Where(static request => request.Path is Prompt or History or View or Upload).ToArray();

    private static Task<AiWireHost> Start(
        AiWireServer server, TimeProvider? clock = null, bool useConnectionString = false,
        bool retries = false, int timeoutSeconds = 180, string defaultModel = ComfyUiWire.DefaultModel)
    {
        ComfyUiWire.Setup(server);
        return AiWireHost.Start(new Dictionary<string, string?>
        {
            [useConnectionString ? "ConnectionStrings:ComfyUi" : "Koan:Ai:ComfyUi:Endpoint"] = server.BaseUrl,
            ["Koan:Providers:Ai.Imagine"] = "comfyui",
            ["Koan:Ai:ComfyUi:DefaultCheckpoint"] = defaultModel,
            ["Koan:Ai:ComfyUi:TimeoutSeconds"] = timeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Koan:Ai:Retry:Enabled"] = retries ? "true" : "false",
            ["Koan:Ai:Retry:BaseDelayMilliseconds"] = "100",
            ["Koan:Ai:Retry:MaxAttempts"] = "2"
        }, AiWireHost.DefaultEnvironment, clock is null ? null : services => services.AddSingleton(clock), Ct);
    }
}
