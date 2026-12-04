using Koan.AI.Contracts.Models;

namespace Koan.AI.Contracts.Adapters;

/// <summary>A provider that transcribes live audio into segments natively.</summary>
public interface ITranscribeStream : ITranscribe
{
    /// <summary>Open the native transcribe stream.</summary>
    IAsyncEnumerable<TranscribeSegment> StreamTranscribe(Stream audioStream, TranscribeRequest request, CancellationToken ct = default);
}
