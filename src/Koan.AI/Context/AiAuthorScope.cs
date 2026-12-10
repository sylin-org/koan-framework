using System;
using System.Threading;
using Koan.AI.Contracts.Models;

namespace Koan.AI.Context;

/// <summary>
/// AI-0050: the flow whose prompts a remote caller wrote (<see cref="Ai.AsCaller"/>). It only ever marks a flow as the
/// caller's: nothing inside it marks the flow back as the application's, and a request's own
/// <see cref="AiConversationContext.Author"/> cannot lower it.
/// </summary>
internal static class AiAuthorScope
{
    private static readonly AsyncLocal<bool> CallerFlow = new();

    /// <summary>Whether the calling flow is inside <see cref="Ai.AsCaller"/>.</summary>
    internal static bool IsCaller => CallerFlow.Value;

    /// <summary>Marks the calling flow as the caller's until the result is disposed.</summary>
    internal static IDisposable Enter()
    {
        var previous = CallerFlow.Value;
        CallerFlow.Value = true;
        return new Exit(previous);
    }

    /// <summary>Who wrote <paramref name="request"/>: the caller when the flow or the request says so.</summary>
    internal static AiAuthor Of(AiChatRequest request)
        => IsCaller || request.Context?.Author == AiAuthor.Caller ? AiAuthor.Caller : AiAuthor.Application;

    private sealed class Exit(bool previous) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) CallerFlow.Value = previous;
        }
    }
}
