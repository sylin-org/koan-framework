namespace Koan.AI.Contracts.Models;

/// <summary>Who wrote a prompt (AI-0050): what the router reads before it sends the prompt to a source that can act on
/// its host (<see cref="AiReach.HostAgent"/>).</summary>
public enum AiAuthor
{
    /// <summary>The application composed it. The default: a prompt made in process is the application's as far as
    /// the framework can tell, even when it carries a user's text.</summary>
    Application,

    /// <summary>A remote caller wrote it: Koan's HTTP and MCP projections mark every prompt they bind, and
    /// <see cref="Ai.AsCaller"/> marks the prompts of a flow.</summary>
    Caller
}
