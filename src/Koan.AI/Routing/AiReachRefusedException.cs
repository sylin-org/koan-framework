namespace Koan.AI.Routing;

/// <summary>
/// AI-0050: a prompt a remote caller wrote that the router will not send, because the only source it could go to can
/// act on its host (<see cref="Contracts.AiReach.HostAgent"/>) and its options do not consent. The message names the
/// setting that would consent; it carries no credential and no prompt text.
/// </summary>
public sealed class AiReachRefusedException : InvalidOperationException
{
    /// <summary>A refusal of the source <paramref name="sourceId"/>, saying why and what to set in
    /// <paramref name="message"/>.</summary>
    public AiReachRefusedException(string sourceId, string message)
        : base(message)
    {
        SourceId = sourceId;
    }

    /// <summary>The source the prompt was not sent to, by provider id.</summary>
    public string SourceId { get; }
}
