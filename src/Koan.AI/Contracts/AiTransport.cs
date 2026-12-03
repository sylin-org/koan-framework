namespace Koan.AI.Contracts;

/// <summary>How a source reaches its models (Ai§1): the class election orders by and the environment gate applies to.</summary>
public enum AiTransport
{
    /// <summary>A server on this machine or network, or in process: Ollama, LM Studio, llama.cpp, ComfyUI, ONNX.</summary>
    Local,

    /// <summary>A locally installed CLI signed in with a developer's subscription: codex, claude, gemini, agy. Election
    /// prefers a usable one, and the environment gate in its profile applies.</summary>
    Subscription,

    /// <summary>A vendor's HTTP API with a key: OpenAI, GLM, Gemini, Anthropic.</summary>
    Cloud
}
