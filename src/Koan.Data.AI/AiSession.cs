using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;

namespace Koan.AI;

/// <summary>
/// A single turn in a persisted <see cref="AiSession"/> conversation.
/// </summary>
public sealed record AiSessionTurn(string Role, string Content, DateTimeOffset AtUtc);

/// <summary>
/// Entity-backed multi-turn conversation memory for <see cref="AiAgent"/> sessions.
/// Automatically inherits ambient tenant and scope isolation.
/// </summary>
[FrameworkEntity]
public sealed class AiSession : Entity
{
    public string AgentName { get; set; } = "";

    public List<AiSessionTurn> Turns { get; set; } = [];

    [Timestamp(OnSave = true)]
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
