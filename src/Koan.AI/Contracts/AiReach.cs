namespace Koan.AI.Contracts;

/// <summary>
/// What a source can reach besides its answer (AI-0050): a declaration the adapter makes about itself. It is not the
/// login class (<see cref="AiTransport"/>): a subscription CLI and a keyed model endpoint differ in what they can touch,
/// not only in how they sign in.
/// </summary>
public enum AiReach
{
    /// <summary>Answers from its weights; it has no access to the machine it runs on.</summary>
    Model,

    /// <summary>A program that can act on the machine it runs on (read files, run tools): a subscription CLI. The router
    /// does not send it a prompt a remote caller wrote unless its profile's <see cref="AiProfile.CallerPrompts"/>
    /// consents.</summary>
    HostAgent
}
