using System.Text.Json;
using Koan.AI.Catalog;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;
using Koan.AI.Resilience;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Core.Security;
using Koan.Testing;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.AI.Connectors.Testing;

/// <summary>The scenarios an AI adapter's derived conformance class answers in its own native wire.</summary>
public enum AiCase
{
    /// <summary>A plain chat answer: <see cref="AiConformance.ChatText"/>, finish stop, the family's usage and model.</summary>
    Chat,

    /// <summary>A stream of two text deltas (<see cref="AiConformance.StreamDeltas"/>), finish stop, the family's usage.</summary>
    StreamText,

    /// <summary>A stream with one text delta, then one native tool call whose arguments arrive in fragments.</summary>
    StreamToolCall,

    /// <summary>A chat answer that is one native tool call (<see cref="AiConformance.ToolName"/>,
    /// <see cref="AiConformance.ToolArguments"/>) and finishes as tool calls.</summary>
    ToolCall,

    /// <summary>A chat answer whose text is <see cref="AiConformance.TypedJson"/>, finish stop.</summary>
    Typed,

    /// <summary>A chat answer the model refused (the native refusal finish). Not asked of an adapter whose wire has no
    /// refusal (<see cref="AiConformance.Refuses"/>).</summary>
    Refused,

    /// <summary>A chat answer cut at the output limit (the native length finish), with a partial text.</summary>
    Truncated,

    /// <summary>A chat answer that finishes normally but whose text is not JSON; the same answer on every call.</summary>
    Unparseable,

    /// <summary>The model route, listing <see cref="AiConformance.Models"/>. Served on every boot, before any other scenario.</summary>
    Models,

    /// <summary>A 200 stream that yields the first delta of <see cref="AiConformance.StreamDeltas"/>, then an error event.</summary>
    StreamError
}

/// <summary>
/// The AI family's conformance class (Ai§9, ARCH-0151). It derives core's <see cref="AdapterConformance"/>, so an AI
/// adapter's test project derives this one and supplies the adapter's node, its settings, and its native wire for each
/// <see cref="AiCase"/>; the capability specs here then run on the real adapter through a real <c>AddKoan()</c> host
/// against a loopback <see cref="AiWireServer"/>. A spec reads the node's capability binding and passes when the
/// adapter does not bind the capability it proves.
/// </summary>
/// <remarks>
/// Every spec boots its own host and server. The values a spec expects are the constants of this class; a derived class
/// scripts them into its native wire and is data only.
/// </remarks>
public abstract class AiConformance : AdapterConformance
{
    /// <summary>The model every spec names on its request, and the one the scripted answers report.</summary>
    public const string ChatModel = "wire-model-a";

    /// <summary>The models <see cref="AiCase.Models"/> lists, in order.</summary>
    public static readonly IReadOnlyList<string> Models = [ChatModel, "wire-model-b"];

    /// <summary>The text of <see cref="AiCase.Chat"/>.</summary>
    public const string ChatText = "Hello from the wire.";

    /// <summary>The two text deltas of a stream, in order.</summary>
    public static readonly IReadOnlyList<string> StreamDeltas = ["Hel", "lo."];

    /// <summary>The input tokens every scripted answer reports.</summary>
    public const int TokensIn = 11;

    /// <summary>The output tokens every scripted answer reports, as the call's total.</summary>
    public const int TokensOut = 7;

    /// <summary>The tool every tool-call scenario calls.</summary>
    public const string ToolName = "lookup_weather";

    /// <summary>The arguments of that call, as compact JSON.</summary>
    public const string ToolArguments = """{"city":"Seattle"}""";

    /// <summary>The text of <see cref="AiCase.Typed"/>: an instance of <see cref="Reply"/>.</summary>
    public const string TypedJson = """{"summary":"fine","confidence":0.5}""";

    /// <summary>The value <see cref="TypedJson"/> reads as.</summary>
    public static readonly Reply TypedValue = new("fine", 0.5);

    /// <summary>The type a typed spec asks for.</summary>
    /// <param name="Summary">A summary.</param>
    /// <param name="Confidence">A confidence.</param>
    public sealed record Reply(string Summary, double Confidence);

    /// <summary>
    /// Scripts the adapter's native wire for <paramref name="scenario"/> on <paramref name="server"/>: a persistent
    /// handler (<see cref="AiWireServer.Handle(Func{AiWireExchange, bool}, Func{AiWireExchange, AiWireResponse})"/>)
    /// answering the adapter's own route. Called with <see cref="AiCase.Models"/> first on every boot, then with the
    /// spec's scenario, before the host starts.
    /// </summary>
    /// <param name="server">The loopback server.</param>
    /// <param name="scenario">What the wire answers.</param>
    protected abstract void Answer(AiWireServer server, AiCase scenario);

    /// <summary>The environment variables the adapter falls back to for a credential. A spec that boots without a
    /// credential clears them for its duration, so a developer's real key never joins.</summary>
    protected virtual IReadOnlyList<string> CredentialEnvironment => [];

    /// <summary>Whether the vendor's wire has a refusal finish. One that has none (Gemini blocks, it does not refuse)
    /// answers false, and <see cref="AiCase.Refused"/> is not asked of it.</summary>
    protected virtual bool Refuses => true;

    /// <summary>
    /// <c>ChatSpec</c> (Ai§4 <c>IChat</c>): an answer carries its text, finish <see cref="AiFinishReason.Stop"/>, the
    /// wire's usage, the model that answered and the adapter's id.
    /// </summary>
    [Fact]
    public async Task ChatSpec()
    {
        await using var boot = await Boot(AiCase.Chat);
        if (boot.Node.Capabilities.Get<IChat>() is not { } chat) return;

        var response = await chat.Chat(Request("Say hello."), TestContext.Current.CancellationToken);

        Assert.Equal(ChatText, response.Text);
        Assert.Equal(AiFinishReason.Stop, response.Finish);
        Assert.Equal(TokensIn, response.TokensIn);
        Assert.Equal(TokensOut, response.TokensOut);
        Assert.Equal(ChatModel, response.Model);
        Assert.Equal(chat.Id, response.AdapterId);
        Assert.Null(response.ToolCalls);
    }

    /// <summary>
    /// <c>StreamParity</c> (Ai§3 Stream parity, Ai§4 <c>IChatStream</c>): text deltas arrive in order; the final chunk
    /// carries the complete tool calls, the finish reason and the usage; a cancelled stream throws
    /// <see cref="OperationCanceledException"/>; an error event inside the stream fails it with
    /// <see cref="AdapterFailureException"/> while the chunks already yielded stand.
    /// </summary>
    [Fact]
    public async Task StreamParity()
    {
        await using (var text = await Boot(AiCase.StreamText))
        {
            if (text.Node.Capabilities.Get<IChatStream>() is not { } stream) return;

            var chunks = await Collect(stream.Stream(Request("Say hello."), TestContext.Current.CancellationToken));
            Assert.Equal(StreamDeltas, chunks.Where(static c => !string.IsNullOrEmpty(c.DeltaText)).Select(static c => c.DeltaText!));
            var last = chunks[^1];
            Assert.True(string.IsNullOrEmpty(last.DeltaText), "The final chunk carries no text.");
            Assert.Equal(AiFinishReason.Stop, last.Finish);
            Assert.Equal(TokensIn, last.TokensIn);
            Assert.Equal(TokensOut, last.TokensOut);
            Assert.Equal(stream.Id, last.AdapterId);
            Assert.Null(last.ToolCalls);
            Assert.Equal(1, chunks.Count(static c => c.Finish is not null));
        }

        await using (var calls = await Boot(AiCase.StreamToolCall))
        {
            var stream = calls.Node.Capabilities.Get<IChatStream>()!;
            var chunks = await Collect(stream.Stream(Request("Weather?", withTool: true), TestContext.Current.CancellationToken));
            var last = chunks[^1];
            Assert.Equal(AiFinishReason.ToolCalls, last.Finish);
            Assert.Equal(TokensIn, last.TokensIn);
            Assert.Equal(TokensOut, last.TokensOut);
            AssertCall(Assert.Single(last.ToolCalls ?? []));
            Assert.All(chunks.Take(chunks.Count - 1), static c => Assert.Null(c.ToolCalls));
        }

        await using (var cancelled = await Boot(AiCase.StreamText))
        {
            var stream = cancelled.Node.Capabilities.Get<IChatStream>()!;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            {
                await foreach (var _ in stream.Stream(Request("Say hello."), cts.Token))
                {
                    await cts.CancelAsync();
                }
            });
        }

        await using (var broken = await Boot(AiCase.StreamError))
        {
            var stream = broken.Node.Capabilities.Get<IChatStream>()!;
            var yielded = new List<string>();
            var failure = await Assert.ThrowsAsync<AdapterFailureException>(async () =>
            {
                await foreach (var chunk in stream.Stream(Request("Say hello."), TestContext.Current.CancellationToken))
                {
                    if (!string.IsNullOrEmpty(chunk.DeltaText)) yielded.Add(chunk.DeltaText);
                }
            });
            Assert.Equal([StreamDeltas[0]], yielded);
            Assert.NotNull(failure.NodeId);
        }
    }

    /// <summary>
    /// <c>ToolCallSpec</c> (Ai§4 <c>IToolCalls</c>): a native tool call comes back complete (name, id, arguments) on
    /// chat, finishing <see cref="AiFinishReason.ToolCalls"/>, and on the stream's final chunk.
    /// </summary>
    [Fact]
    public async Task ToolCallSpec()
    {
        await using var boot = await Boot(AiCase.ToolCall);
        if (boot.Node.Capabilities.Get<IToolCalls>() is not { } tools) return;

        var response = await tools.Chat(Request("Weather?", withTool: true), TestContext.Current.CancellationToken);

        Assert.Equal(AiFinishReason.ToolCalls, response.Finish);
        AssertCall(Assert.Single(response.ToolCalls ?? []));

        if (tools is IChatStream stream)
        {
            await using var streamed = await Boot(AiCase.StreamToolCall);
            var chunks = await Collect(streamed.Node.Capabilities.Get<IChatStream>()!
                .Stream(Request("Weather?", withTool: true), TestContext.Current.CancellationToken));
            AssertCall(Assert.Single(chunks[^1].ToolCalls ?? []));
            Assert.NotNull(stream);
        }
    }

    /// <summary>
    /// <c>NativeSchemaSpec</c> (Ai§3 Typed output, Ai§4 <c>INativeSchema</c>): a typed call returns the parsed value; a
    /// refused answer fails <see cref="AdapterFailureException"/> refined <see cref="AiFailureKind.Refused"/>, a
    /// truncated one <see cref="AiFailureKind.Truncated"/>, and one that does not parse
    /// <see cref="AdapterFailureKind.InvalidResponse"/>. No adapter throws for the first two; the layer does.
    /// </summary>
    [Fact]
    public async Task NativeSchemaSpec()
    {
        await using (var typed = await Boot(AiCase.Typed))
        {
            if (typed.Node.Capabilities.Get<INativeSchema>() is null) return;

            using var _ = typed.Host.Enter();
            var value = await Ai.Understand<Reply>("Summarize.", options: Options(), ct: TestContext.Current.CancellationToken);
            Assert.Equal(TypedValue, value);
        }

        if (Refuses)
        {
            await using var refused = await Boot(AiCase.Refused);
            using var _ = refused.Host.Enter();
            var failure = await Assert.ThrowsAsync<AdapterFailureException>(() =>
                Ai.Understand<Reply>("Summarize.", options: Options(), ct: TestContext.Current.CancellationToken));
            Assert.Equal(AiFailureKind.Refused, failure.Meaning.FamilyKind);
            Assert.Equal(AdapterFailureKind.InvalidRequest, failure.Kind);
            Assert.False(failure.RetrySafe);
        }

        await using (var truncated = await Boot(AiCase.Truncated))
        {
            using var _ = truncated.Host.Enter();
            var failure = await Assert.ThrowsAsync<AdapterFailureException>(() =>
                Ai.Understand<Reply>("Summarize.", options: Options(), ct: TestContext.Current.CancellationToken));
            Assert.Equal(AiFailureKind.Truncated, failure.Meaning.FamilyKind);
            Assert.Equal(AdapterFailureKind.InvalidRequest, failure.Kind);
        }

        await using (var unreadable = await Boot(AiCase.Unparseable))
        {
            using var _ = unreadable.Host.Enter();
            var failure = await Assert.ThrowsAsync<AdapterFailureException>(() =>
                Ai.Understand<Reply>("Summarize.", options: Options(), ct: TestContext.Current.CancellationToken));
            Assert.Equal(AdapterFailureKind.InvalidResponse, failure.Kind);
            Assert.Null(failure.Meaning.FamilyKind);
        }
    }

    /// <summary>
    /// <c>CatalogSpec</c> (Ai§4 <c>IAiModelCatalog</c>, Ai§8): the node's catalog snapshot, read once at startup, is
    /// authoritative and lists the scripted <see cref="Models"/>. The node runs, and reads its catalog, on first use.
    /// </summary>
    [Fact]
    public async Task CatalogSpec()
    {
        await using var boot = await Boot(AiCase.Chat);
        if (boot.Node.Capabilities.Get<IAiModelCatalog>() is null) return;

        await boot.Node.Ready(TestContext.Current.CancellationToken);
        var slot = AiSourceSlot.Of(boot.Node);
        Assert.NotNull(slot);
        var snapshot = slot.Catalog.Last;
        Assert.True(snapshot is not null, $"The catalog of '{boot.Node.Id}' was not read at startup.");
        Assert.True(snapshot.Authoritative, "A snapshot read from the model route is authoritative.");
        Assert.Equal(Models, snapshot.Models.Select(static m => m.Name));
    }

    /// <summary>
    /// <c>CredentialPresence</c> (Ai§9, Ai§3 Credentials at use): booted with no credential, an adapter whose profile
    /// requires one is unavailable for it (reason <see cref="AdapterReason.NotConfigured"/>: a credential
    /// found in no source; Unauthenticated is a presented credential refused, Ai§3), a call fails, and the wire server saw no request.
    /// </summary>
    [Fact]
    public async Task CredentialPresence()
    {
        var saved = CredentialEnvironment.ToDictionary(static name => name, static name => Environment.GetEnvironmentVariable(name));
        try
        {
            foreach (var name in saved.Keys) Environment.SetEnvironmentVariable(name, null);

            await using var boot = await Boot(AiCase.Chat, credential: string.Empty);
            if (boot.Node.Declaration.Profile.Credential.Need != CredentialNeed.Required) return;

            var failure = await Record.ExceptionAsync(async () =>
            {
                var chat = boot.Node.Capabilities.Get<IChat>()
                    ?? throw new InvalidOperationException($"'{boot.Node.Id}' binds no IChat.");
                await chat.Chat(Request("Say hello."), TestContext.Current.CancellationToken);
            });

            Assert.NotNull(failure);
            Assert.Equal(NodeState.Unavailable, boot.Node.Status.State);
            Assert.Equal(AdapterReason.NotConfigured, boot.Node.Status.Reason);
            Assert.Empty(boot.Server.Exchanges);
        }
        finally
        {
            foreach (var (name, value) in saved) Environment.SetEnvironmentVariable(name, value);
        }
    }

    private static AiChatRequest Request(string text, bool withTool = false) => new()
    {
        Model = ChatModel,
        Messages = [new AiMessage("user", text)],
        Tools = withTool
            ? [new AiToolDefinition(ToolName, "Look up current weather for a city",
                """{"type":"object","properties":{"city":{"type":"string"}},"required":["city"]}""")]
            : null
    };

    private static ChatOptions Options() => new() { Model = ChatModel };

    private static void AssertCall(AiToolCall call)
    {
        Assert.Equal(ToolName, call.Name);
        Assert.False(string.IsNullOrWhiteSpace(call.Id), "A native tool call carries its id.");
        using var arguments = JsonDocument.Parse(call.ArgumentsJson ?? "");
        using var expected = JsonDocument.Parse(ToolArguments);
        Assert.Equal(expected.RootElement.GetRawText(), arguments.RootElement.GetRawText());
    }

    private static async Task<List<AiChatChunk>> Collect(IAsyncEnumerable<AiChatChunk> stream)
    {
        var chunks = new List<AiChatChunk>();
        await foreach (var chunk in stream) chunks.Add(chunk);
        Assert.NotEmpty(chunks);
        return chunks;
    }

    // One host on one server, the scenario scripted before start; the models route answers on every boot, so the
    // node's catalog is read at startup. Settings are the derived class's own.
    private async Task<Booted> Boot(AiCase scenario, string? credential = null)
    {
        var server = await AiWireServer.Start(TestContext.Current.CancellationToken);
        try
        {
            Answer(server, AiCase.Models);
            Answer(server, scenario);
            var builder = KoanIntegrationHost.Configure().WithSetting("Koan:Environment", "Test");
            Configure(builder, new Uri(server.BaseUrl).Port, credential ?? $"koan-credential-{Guid.CreateVersion7():n}");
            builder.ConfigureServices(static services => services.AddKoan());
            var host = await builder.Start(TestContext.Current.CancellationToken);
            var graph = host.Services.GetRequiredService<AdapterGraph>();
            if (!graph.TryGetNode(Node, out var node))
            {
                await host.DisposeAsync();
                throw new InvalidOperationException(
                    $"No node '{Node}' is declared in the host's graph; declared: {string.Join(", ", graph.Nodes.Select(static n => n.Id))}.");
            }

            return new Booted(host, node, server);
        }
        catch
        {
            await server.DisposeAsync();
            throw;
        }
    }

    private sealed class Booted(IntegrationHost host, AdapterNode node, AiWireServer server) : IAsyncDisposable
    {
        public IntegrationHost Host => host;

        public AdapterNode Node => node;

        public AiWireServer Server => server;

        public async ValueTask DisposeAsync()
        {
            await host.DisposeAsync();
            await server.DisposeAsync();
        }
    }
}
