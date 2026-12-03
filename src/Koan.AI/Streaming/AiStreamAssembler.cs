using System.Text;
using Koan.AI.Contracts.Models;

namespace Koan.AI.Streaming;

/// <summary>
/// Builds the chunks of one streamed answer (Ai§5 T2, Ai§3 Stream parity): text deltas in order, tool-call deltas
/// assembled into complete calls, usage turned from the provider's shape into increments, and one final chunk that
/// carries the complete tool calls, the finish reason and the call's usage. One assembler serves one stream.
/// </summary>
/// <param name="adapterId">The adapter id every chunk reports.</param>
/// <param name="usage">How the provider reports usage.</param>
public sealed class AiStreamAssembler(string adapterId, UsageShape usage)
{
    private readonly SortedDictionary<int, ToolCallParts> _calls = new();
    private int _index;
    private int? _tokensIn;
    private int? _tokensOut;
    private int _reportedOut;
    private string? _model;
    private AiFinishReason? _finish;
    private string? _nativeFinish;

    /// <summary>A text delta as the next chunk, carrying any output tokens reported since the last chunk; null when
    /// there is no text. A model the provider names is kept for every later chunk.</summary>
    /// <param name="delta">The text that arrived, or null.</param>
    /// <param name="model">The model the provider names, if it does.</param>
    public AiChatChunk? Text(string? delta, string? model = null)
    {
        Model(model);
        if (string.IsNullOrEmpty(delta))
        {
            return null;
        }

        return new AiChatChunk { DeltaText = delta, Index = _index++, Model = _model, AdapterId = adapterId, TokensOutInc = TakeIncrement() };
    }

    private void Model(string? model)
    {
        if (!string.IsNullOrWhiteSpace(model))
        {
            _model = model;
        }
    }

    /// <summary>
    /// A piece of the tool call at <paramref name="index"/>: its id and name when they arrive, and a fragment of its
    /// arguments JSON, appended in order.
    /// </summary>
    /// <param name="index">The provider's position for the call.</param>
    /// <param name="id">The call id, when this piece carries it.</param>
    /// <param name="name">The tool name, when this piece carries it.</param>
    /// <param name="arguments">A fragment of the arguments JSON, or null.</param>
    public void ToolCallDelta(int index, string? id, string? name, string? arguments)
    {
        if (!_calls.TryGetValue(index, out var parts))
        {
            parts = new ToolCallParts();
            _calls[index] = parts;
        }

        parts.Id ??= string.IsNullOrWhiteSpace(id) ? null : id;
        parts.Name ??= string.IsNullOrWhiteSpace(name) ? null : name;
        parts.Arguments.Append(arguments);
    }

    /// <summary>A usage report, read in the provider's <see cref="UsageShape"/>. A count the report leaves out keeps
    /// what is known.</summary>
    /// <param name="tokensIn">Input tokens, or null.</param>
    /// <param name="tokensOut">Output tokens, or null.</param>
    public void Usage(int? tokensIn, int? tokensOut)
    {
        _tokensIn = Combine(_tokensIn, tokensIn);
        _tokensOut = Combine(_tokensOut, tokensOut);
    }

    /// <summary>Why the model stopped, as the adapter's <c>FinishMap</c> read it, and the provider's own string.</summary>
    /// <param name="finish">The shared word, or null when the map does not know the string.</param>
    /// <param name="native">The provider's string.</param>
    public void Finish(AiFinishReason? finish, string? native)
    {
        _finish = finish ?? _finish;
        _nativeFinish = string.IsNullOrWhiteSpace(native) ? _nativeFinish : native;
    }

    /// <summary>
    /// The final chunk: complete tool calls, the finish reason (<see cref="AiFinishReason.ToolCalls"/> when calls
    /// arrived and the provider said nothing else), the call's usage, and the output tokens not yet reported.
    /// </summary>
    public AiChatChunk Final()
    {
        var calls = _calls.Values.Select(static parts => parts.ToCall()).ToList();
        return new AiChatChunk
        {
            Index = _index++,
            Model = _model,
            AdapterId = adapterId,
            ToolCalls = calls.Count > 0 ? calls : null,
            Finish = _finish ?? (calls.Count > 0 ? AiFinishReason.ToolCalls : null),
            NativeFinish = _nativeFinish,
            TokensIn = _tokensIn,
            TokensOut = _tokensOut,
            TokensOutInc = TakeIncrement()
        };
    }

    /// <summary>
    /// The layer's stream for a provider that answers only whole (Ai§4: <c>IChat</c> without <c>IChatStream</c>): the
    /// text as one chunk, then the final chunk with the answer's tool calls, finish and usage.
    /// </summary>
    /// <param name="response">The whole answer.</param>
    /// <param name="ct">Cancels before the chunks are yielded.</param>
    public static async IAsyncEnumerable<AiChatChunk> Single(
        AiChatResponse response,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(response);
        ct.ThrowIfCancellationRequested();
        await Task.CompletedTask.ConfigureAwait(false);

        var assembler = new AiStreamAssembler(response.AdapterId ?? "", UsageShape.Cumulative);
        var index = 0;
        foreach (var call in response.ToolCalls ?? [])
        {
            assembler.ToolCallDelta(index++, call.Id, call.Name, call.ArgumentsJson);
        }

        assembler.Usage(response.TokensIn, response.TokensOut);
        assembler.Finish(response.Finish, response.NativeFinish);
        if (assembler.Text(response.Text, response.Model) is { } text)
        {
            yield return text;
        }

        yield return assembler.Final();
    }

    private int? Combine(int? known, int? reported)
        => reported is not { } value ? known
            : usage == UsageShape.Cumulative ? value
            : (known ?? 0) + value;

    private int? TakeIncrement()
    {
        if (_tokensOut is not { } total || total <= _reportedOut)
        {
            return null;
        }

        var increment = total - _reportedOut;
        _reportedOut = total;
        return increment;
    }

    private sealed class ToolCallParts
    {
        public string? Id { get; set; }

        public string? Name { get; set; }

        public StringBuilder Arguments { get; } = new();

        public AiToolCall ToCall()
        {
            var arguments = Arguments.ToString();
            return new AiToolCall
            {
                Id = Id,
                Name = Name ?? "",
                ArgumentsJson = string.IsNullOrWhiteSpace(arguments) ? "{}" : arguments
            };
        }
    }
}
