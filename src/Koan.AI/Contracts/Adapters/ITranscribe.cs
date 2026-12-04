using Koan.AI.Contracts.Models;

namespace Koan.AI.Contracts.Adapters;

/// <summary>
/// Speech-to-text adapter (audio → text). Protocol category.
/// Providers: whisper.cpp, Speaches, Deepgram, AssemblyAI, OpenAI.
/// </summary>
public interface ITranscribe : IAiProvider
{
    /// <summary>Transcribe audio to text.</summary>
    Task<TranscribeResponse> Transcribe(TranscribeRequest request, CancellationToken ct = default);
}
