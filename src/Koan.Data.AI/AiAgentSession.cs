using System.Security.Claims;
using System.Text.Json;
using Koan.AI.Contracts.Models;
using Koan.Core.Json;
using Koan.Data.Abstractions;
using Koan.Data.Core;

namespace Koan.AI;

/// <summary>
/// Fluent multi-turn session runner for an <see cref="AiAgent"/> backed by <see cref="AiSession"/>.
/// </summary>
public sealed class AiAgentSession<TAgent>
    where TAgent : AiAgent, new()
{
    public string SessionId { get; }
    public int MaxHistoryTurns { get; }

    internal AiAgentSession(string sessionId, int maxHistoryTurns)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentOutOfRangeException.ThrowIfNegative(maxHistoryTurns);
        SessionId = sessionId;
        MaxHistoryTurns = maxHistoryTurns;
    }

    public async Task<string> Ask(
        object promptOrInput,
        ClaimsPrincipal? user = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(promptOrInput);

        var (session, history) = await LoadSessionAndHistory(ct).ConfigureAwait(false);
        var reply = await AiAgentRunner.RunAsync(typeof(TAgent), promptOrInput, user, ct, history).ConfigureAwait(false);

        await AppendAndSave(session, promptOrInput, reply, ct).ConfigureAwait(false);
        return reply;
    }

    public async Task<TOut> Ask<TOut>(
        object promptOrInput,
        ClaimsPrincipal? user = null,
        CancellationToken ct = default)
    {
        var text = await Ask(promptOrInput, user, ct).ConfigureAwait(false);
        if (AiShape.TryParse<TOut>(text, out var parsed, out _) && parsed is not null)
        {
            return parsed;
        }

        return await Ai.Understand<TOut>(text, instruction: null, options: null, ct).ConfigureAwait(false);
    }

    public async Task<AiTraced<string>> AskTraced(
        object promptOrInput,
        ClaimsPrincipal? user = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(promptOrInput);

        var (session, history) = await LoadSessionAndHistory(ct).ConfigureAwait(false);
        var traced = await Ai.Traced(() => AiAgentRunner.RunAsync(typeof(TAgent), promptOrInput, user, ct, history)).ConfigureAwait(false);

        await AppendAndSave(session, promptOrInput, traced.Value, ct).ConfigureAwait(false);
        return traced;
    }

    private async Task<(AiSession Session, AiMessage[] History)> LoadSessionAndHistory(CancellationToken ct)
    {
        var session = await AiSession.Get(SessionId, ct).ConfigureAwait(false)
            ?? new AiSession
            {
                Id = SessionId,
                AgentName = typeof(TAgent).Name
            };

        if (MaxHistoryTurns == 0 || session.Turns.Count == 0)
        {
            return (session, []);
        }

        var history = session.Turns
            .TakeLast(MaxHistoryTurns)
            .Select(static t => new AiMessage(t.Role, t.Content))
            .ToArray();

        return (session, history);
    }

    private static async Task AppendAndSave(
        AiSession session,
        object promptOrInput,
        string reply,
        CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        session.Turns.Add(new AiSessionTurn("user", FormatUserTurn(promptOrInput), now));
        session.Turns.Add(new AiSessionTurn("assistant", reply, DateTimeOffset.UtcNow));

        if (string.IsNullOrWhiteSpace(session.AgentName))
        {
            session.AgentName = typeof(TAgent).Name;
        }

        await session.Save(ct).ConfigureAwait(false);
    }

    private static string FormatUserTurn(object input)
    {
        if (input is string text)
        {
            return text;
        }

        if (input is IEntity entity)
        {
            return EntityUnderstandingExtensions.SerializeScrubbed(entity);
        }

        var type = input.GetType();
        if (type.IsPrimitive || input is decimal || input is DateTime || input is DateTimeOffset || input is Guid)
        {
            return input.ToString() ?? "";
        }

        return JsonSerializer.Serialize(input, type, KoanJson.WireOptions);
    }
}

public static class AiAgentSessionExtensions
{
    extension<TAgent>(TAgent) where TAgent : AiAgent, new()
    {
        /// <summary>
        /// Binds this <see cref="AiAgent"/> to a persisted <see cref="AiSession"/> for multi-turn conversation memory.
        /// </summary>
        public static AiAgentSession<TAgent> InSession(string sessionId, int maxHistoryTurns = 12)
            => new(sessionId, maxHistoryTurns);
    }
}
