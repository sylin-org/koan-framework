using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;

namespace Koan.AI.Routing;

/// <summary>
/// AI-0050, the one rule for a prompt a remote caller wrote: a source that can act on its host
/// (<see cref="AiReach.HostAgent"/>) takes it only when its profile's <see cref="AiProfile.CallerPrompts"/> carries the
/// options' consent, in every environment; a verb other than chat never runs on such a source for a caller. Compose
/// elects by it and the router refuses by it, with the same words.
/// </summary>
internal static class AiCallerReach
{
    /// <summary>The option, on a host agent's own options, that consents to caller prompts.</summary>
    internal const string Setting = "AllowCallerPrompts";

    /// <summary>Whether a source with <paramref name="profile"/> takes a prompt a remote caller wrote.</summary>
    internal static bool Serves(AiProfile profile)
        => profile.Reach != AiReach.HostAgent || profile.CallerPrompts is { Consent: true };

    /// <summary>What would let <paramref name="source"/> take a caller's prompt, as a sentence naming the setting.</summary>
    internal static string Remedy(IAiProvider source)
        => source.Ai.CallerPrompts is { } consent
            ? $"To allow it: {consent.Remedy}."
            : $"Its adapter declares no {Setting} consent, so no setting allows it; route callers to a model source.";

    /// <summary>A caller's prompt that named <paramref name="source"/> (a route hint, a scope or a URL pin).</summary>
    internal static AiReachRefusedException Named(IAiProvider source, AiVerb verb)
        => new(source.Id,
            $"The AI source '{source.Id}' can act on the host it runs on, and does not take a caller's {verb} prompt. " +
            Remedy(source));

    /// <summary>A caller's prompt for <paramref name="verb"/> whose elected source, <paramref name="source"/>, does not
    /// take it, when no other source does (compose's record for callers names none).</summary>
    internal static AiReachRefusedException NoneServes(IAiProvider source, AiVerb verb)
        => new(source.Id,
            $"No AI source that takes a caller's prompt serves {verb} here: '{source.Id}' can act on the host it runs on " +
            "and takes only the application's prompts. " + Remedy(source));

    /// <summary>A verb other than chat on a host agent, asked for in a caller's flow: never run, whatever the options.</summary>
    internal static AiReachRefusedException NeverForCaller(IAiProvider source, AiVerb verb)
        => new(source.Id,
            $"The AI source '{source.Id}' can act on the host it runs on, and never runs {verb} for a caller's prompt. " +
            "Route the verb to another source, or run it outside the caller's flow.");
}
