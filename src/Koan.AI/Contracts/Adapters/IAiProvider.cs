using Koan.AI.Contracts.Models;

namespace Koan.AI.Contracts.Adapters;

/// <summary>
/// Base identity contract for all AI provider adapters (e.g., Ollama, OpenAI).
/// Must be stateless and safe for concurrent use.
///
/// What it can do is its verb interfaces (<see cref="IChat"/>, <see cref="IEmbed"/>, ...), its mechanism and
/// guarantee interfaces (<see cref="IChatStream"/>, <see cref="IToolCalls"/>, <see cref="INativeSchema"/>) and the
/// limits its profile states (<see cref="AiProfile.DefaultLimits"/>); the layer derives the rest.
/// </summary>
public interface IAiProvider
{
    /// <summary>Stable identifier for the adapter instance (e.g., "ollama:local:11434").</summary>
    string Id { get; }

    /// <summary>Human-friendly name, for logs/observability.</summary>
    string Name { get; }

    /// <summary>Provider type (e.g., "ollama", "openai", "lmstudio").</summary>
    string Type { get; }

    /// <summary>An optional model manager surfaced when the adapter can provision or retire models.</summary>
    IAiModelManager? ModelManager => null;

    /// <summary>The AI part of the adapter's profile (Ai§2): declared data, read by the layer.</summary>
    AiProfile Ai { get; }
}
