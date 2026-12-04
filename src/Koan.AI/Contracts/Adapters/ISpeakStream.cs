using Koan.AI.Contracts.Models;

namespace Koan.AI.Contracts.Adapters;

/// <summary>A provider that streams synthesized audio natively.</summary>
public interface ISpeakStream : ISpeak
{
    /// <summary>Open the native speak stream.</summary>
    IAsyncEnumerable<ReadOnlyMemory<byte>> StreamSpeak(SpeakRequest request, CancellationToken ct = default);
}
