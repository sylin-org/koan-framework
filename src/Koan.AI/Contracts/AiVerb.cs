namespace Koan.AI.Contracts;

/// <summary>An AI verb: the operation a verb interface carries, and the key a profile's default model is named by.</summary>
public enum AiVerb
{
    /// <summary><c>IChat</c>.</summary>
    Chat,

    /// <summary><c>IEmbed</c>.</summary>
    Embed,

    /// <summary><c>IImagine</c>.</summary>
    Imagine,

    /// <summary><c>IEdit</c>.</summary>
    Edit,

    /// <summary><c>ITranscribe</c>.</summary>
    Transcribe,

    /// <summary><c>ISpeak</c>.</summary>
    Speak,

    /// <summary><c>IRerank</c>.</summary>
    Rerank,

    /// <summary><c>IEvaluate</c>.</summary>
    Evaluate,

    /// <summary><c>IOcr</c>.</summary>
    Ocr,

    /// <summary><c>IRender</c>.</summary>
    Render
}
