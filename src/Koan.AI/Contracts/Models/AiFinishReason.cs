using System.Text.Json.Serialization;

namespace Koan.AI.Contracts.Models;

/// <summary>
/// Why a model stopped answering (Ai§3 Finish reason), the same word on every provider. The response also carries the
/// provider's own string. A transport that reports none (a subscription CLI) states <see cref="Stop"/> or
/// <see cref="ToolCalls"/> from the shape of its result.
/// </summary>
/// <remarks>It crosses JSON as its name (<c>"Stop"</c>), not its number.</remarks>
[JsonConverter(typeof(JsonStringEnumConverter<AiFinishReason>))]
public enum AiFinishReason
{
    /// <summary>The model finished its answer, or reached a stop sequence.</summary>
    Stop,

    /// <summary>The answer reached the output limit and is cut off.</summary>
    Length,

    /// <summary>The model asks the caller to run one or more tools.</summary>
    ToolCalls,

    /// <summary>The model declined to answer.</summary>
    Refused,

    /// <summary>The provider's safety filter stopped the answer.</summary>
    Blocked
}
