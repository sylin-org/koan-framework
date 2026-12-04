using Koan.AI.Contracts;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.AI;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;
using Koan.AI.Contracts.Sources;
using Koan.AI.Sources;
using Koan.Tests.AI.Unit.Support;
using Koan.Core.Hosting.App;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Tests.AI.Unit.Specs.Client;

/// <summary>
/// NK-033, AI-0041: every protocol verb (Imagine, Transcribe, Speak, Rerank, Edit, Render) resolves its adapter
/// through the host's sources. An explicit or scoped source is required, never weakened to another source; without one
/// the election record names the source, and a verb whose record names none fails with the record's reason.
/// </summary>
[Trait("ADR", "AI-0041")]
[Trait("Category", "Unit")]
public sealed class ProtocolVerbSourceResolution : IAsyncDisposable
{
    private readonly IServiceProvider? _initialHost = AppHost.Current;
    private ServiceProvider? _host;

    public async ValueTask DisposeAsync()
    {
        AppHost.Current = _initialHost;
        if (_host is not null) await _host.DisposeAsync();
    }

    private async Task Compose(params IAiProvider[] adapters)
    {
        _host = await AiTestSources.Compose(adapters, ct: TestContext.Current.CancellationToken);
        AppHost.Current = _host;
    }

    public static IEnumerable<object[]> Verbs() =>
    [
        ["Imagine"], ["Transcribe"], ["Speak"], ["Rerank"], ["Edit"], ["Render"]
    ];

    // Each verb returns the id of the adapter that served it.
    private static async Task<string> Serve(string verb, string? source = null)
    {
        return verb switch
        {
            "Imagine" => Text(source is null
                ? await Koan.AI.Ai.Imagine("p")
                : await Koan.AI.Ai.Imagine("p", new ImagineOptions { Source = source })),
            "Transcribe" => source is null
                ? await Koan.AI.Ai.Transcribe([1])
                : await Koan.AI.Ai.Transcribe([1], new TranscribeOptions { Source = source }),
            "Speak" => Text(source is null
                ? await Koan.AI.Ai.Speak("t")
                : await Koan.AI.Ai.Speak("t", new SpeakOptions { Source = source })),
            "Rerank" => (source is null
                ? await Koan.AI.Ai.Rerank("q", ["d"])
                : await Koan.AI.Ai.Rerank("q", ["d"], new RerankOptions { Source = source }))[0].Document,
            "Edit" => Text(source is null
                ? await Koan.AI.Ai.Edit([1], "i")
                : await Koan.AI.Ai.Edit([1], "i", new EditOptions { Source = source })),
            "Render" => Text(source is null
                ? await Koan.AI.Ai.Render("p")
                : await Koan.AI.Ai.Render("p", new RenderOptions { Source = source })),
            _ => throw new ArgumentOutOfRangeException(nameof(verb))
        };
    }

    private static string Text(byte[] bytes) => Encoding.UTF8.GetString(bytes);

    private static IDisposable ScopeFor(string verb, string source) => verb switch
    {
        "Imagine" => Koan.AI.Ai.Scope(imagine: source),
        "Transcribe" => Koan.AI.Ai.Scope(transcribe: source),
        "Speak" => Koan.AI.Ai.Scope(speak: source),
        "Rerank" => Koan.AI.Ai.Scope(rerank: source),
        "Edit" => Koan.AI.Ai.Scope(edit: source),
        "Render" => Koan.AI.Ai.Scope(render: source),
        _ => throw new ArgumentOutOfRangeException(nameof(verb))
    };

    private Task TwoSources(int fastPriority = 50, int slowPriority = 50)
        => Compose(new ProtocolAdapter("slow", slowPriority), new ProtocolAdapter("fast", fastPriority));

    [Theory, MemberData(nameof(Verbs))]
    public async Task Explicit_source_selects_its_adapter(string verb)
    {
        await TwoSources();

        (await Serve(verb, "fast")).Should().Be("fast");
        (await Serve(verb, "slow")).Should().Be("slow");
    }

    [Theory, MemberData(nameof(Verbs))]
    public async Task Scoped_source_selects_its_adapter_and_an_explicit_source_overrides_it(string verb)
    {
        await TwoSources();

        using (ScopeFor(verb, "fast"))
        {
            (await Serve(verb)).Should().Be("fast");
            (await Serve(verb, "slow")).Should().Be("slow");
        }
    }

    [Theory, MemberData(nameof(Verbs))]
    public async Task An_unknown_source_is_an_error_naming_the_usable_sources(string verb)
    {
        await TwoSources();

        var error = (await Assert.ThrowsAsync<InvalidOperationException>(() => Serve(verb, "nope")));

        error.Message.Should().Contain("'nope'").And.Contain("fast").And.Contain("slow");
    }

    [Theory, MemberData(nameof(Verbs))]
    public async Task A_scoped_unknown_source_is_an_error_not_a_fallback(string verb)
    {
        await TwoSources();

        using (ScopeFor(verb, "nope"))
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Serve(verb));
            error.Message.Should().Contain("'nope'");
        }
    }

    [Fact]
    public async Task A_source_whose_adapter_lacks_the_verb_is_an_error_not_a_fallback()
    {
        await Compose(new ProtocolAdapter("slow"), new ImagineOnlyAdapter("pictures"));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Serve("Transcribe", "pictures"));

        error.Message.Should().Contain("'pictures'").And.Contain("Transcribe").And.Contain("slow");
    }

    [Theory, MemberData(nameof(Verbs))]
    public async Task One_source_serves_when_no_source_is_named(string verb)
    {
        await Compose(new ProtocolAdapter("only"));

        (await Serve(verb)).Should().Be("only");
    }

    [Theory, MemberData(nameof(Verbs))]
    public async Task The_elected_source_serves_when_no_source_is_named(string verb)
    {
        await TwoSources(fastPriority: 80, slowPriority: 50);

        (await Serve(verb)).Should().Be("fast");
    }

    [Fact]
    public async Task A_verb_no_source_serves_fails_with_the_records_reason()
    {
        await Compose(new ImagineOnlyAdapter("pictures"));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Serve("Transcribe"));

        error.Message.Should().Contain("Transcribe").And.Contain("ITranscribe").And.Contain("connector");
    }

    [Fact]
    public async Task Whole_audio_verbs_have_no_native_stream()
    {
        await Compose(new ProtocolAdapter("whole"));
        Koan.AI.Ai.StreamTranscribe(Stream.Null).Should().BeNull();
        Koan.AI.Ai.StreamSpeak("hello").Should().BeNull();
    }

    [Fact]
    public async Task Native_audio_streams_share_a_gate_and_each_has_a_receipt()
    {
        await Compose(new StreamingAudio());
        var ct = TestContext.Current.CancellationToken;
        var traced = await Koan.AI.Ai.Traced(async () =>
        {
            var transcript = Koan.AI.Ai.StreamTranscribe(Stream.Null, ct: ct)!;
            var speech = Koan.AI.Ai.StreamSpeak("hello", ct: ct)!;
            await using var speechChunks = speech.GetAsyncEnumerator(ct);
            Task<bool> firstAudio;
            await using (var segments = transcript.GetAsyncEnumerator(ct))
            {
                (await segments.MoveNextAsync()).Should().BeTrue();
                segments.Current.Text.Should().Be("hello");
                firstAudio = speechChunks.MoveNextAsync().AsTask();
                firstAudio.IsCompleted.Should().BeFalse("transcription holds the only permit");
            }
            (await firstAudio.WaitAsync(TimeSpan.FromSeconds(10), ct)).Should().BeTrue();
            return speechChunks.Current.Length;
        });
        traced.Value.Should().Be(1);
        traced.Receipt.Steps.Select(step => step.Kind).Should().Equal("StreamTranscribe", "StreamSpeak");
    }

    private sealed class StreamingAudio() : ProtocolAdapter("stream", maxConcurrent: 1), ITranscribeStream, ISpeakStream
    {
        public async IAsyncEnumerable<TranscribeSegment> StreamTranscribe(Stream audioStream, TranscribeRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            await Task.CompletedTask;
            yield return new TranscribeSegment { Text = "hello" };
        }

        public async IAsyncEnumerable<ReadOnlyMemory<byte>> StreamSpeak(SpeakRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            await Task.CompletedTask;
            yield return new byte[] { 1 };
        }
    }

    private class ProtocolAdapter(string id, int priority = 50, int maxConcurrent = 0) :
        IImagine, ITranscribe, ISpeak, IRerank, IEdit, IRender
    {
        public AiProfile Ai { get; } = new() { Transport = AiTransport.Local, Priority = priority, MaxConcurrent = maxConcurrent };
        public string Id => id;
        public string Name => id;
        public string Type => id;

        public Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<AiModelDescriptor>>([]);

        private byte[] Mark => Encoding.UTF8.GetBytes(id);

        public Task<ImagineResponse> Imagine(ImagineRequest request, CancellationToken ct = default)
            => Task.FromResult(new ImagineResponse { Image = Mark });

        public Task<TranscribeResponse> Transcribe(TranscribeRequest request, CancellationToken ct = default)
            => Task.FromResult(new TranscribeResponse { Text = id });

        public Task<SpeakResponse> Speak(SpeakRequest request, CancellationToken ct = default)
            => Task.FromResult(new SpeakResponse { Audio = Mark });

        public Task<RerankResponse> Rerank(RerankRequest request, CancellationToken ct = default)
            => Task.FromResult(new RerankResponse
            {
                Documents = [new RankedDocument { Index = 0, Document = id, Score = 1 }]
            });

        public Task<EditResponse> Edit(EditRequest request, CancellationToken ct = default)
            => Task.FromResult(new EditResponse { Image = Mark });

        public Task<RenderResponse> Render(RenderRequest request, CancellationToken ct = default)
            => Task.FromResult(new RenderResponse { Video = Mark });
    }

    private sealed class ImagineOnlyAdapter(string id) : IImagine
    {
        public AiProfile Ai { get; } = new() { Transport = AiTransport.Local };
        public string Id => id;
        public string Name => id;
        public string Type => id;

        public Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<AiModelDescriptor>>([]);

        public Task<ImagineResponse> Imagine(ImagineRequest request, CancellationToken ct = default)
            => Task.FromResult(new ImagineResponse { Image = Encoding.UTF8.GetBytes(id) });
    }
}
