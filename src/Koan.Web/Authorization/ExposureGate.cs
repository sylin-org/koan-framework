using Koan.Core.Composition;

namespace Koan.Web.Authorization;

/// <summary>
/// ARCH-0155 — words the effective gate of an exposure, in the form <see cref="AccessGateEvaluator.Describe"/> produces for each
/// <see cref="ActionGate"/> that must hold, <see cref="KoanExposure.OpenGate"/> where none judges the caller.
/// </summary>
public static class ExposureGate
{
    /// <summary>What a route that ASP.NET's own <c>[Authorize]</c> judges, and no gate of Koan's, is stated as.</summary>
    public const string Authenticated = "authenticated";

    /// <summary>What an Entity action no declaration judges is stated as when the host's default decision forbids it, and what
    /// <see cref="ActionGate.Closed"/> describes itself as (SEC-0046).</summary>
    public const string Closed = "closed";

    /// <summary>
    /// The effective gate of an exposure: every gate in <paramref name="gates"/> that judges the caller, joined; an explicit
    /// <c>anyone</c> or no judging gate at all is <see cref="KoanExposure.OpenGate"/>, or <see cref="Closed"/> where
    /// <paramref name="fallback"/> forbids what nothing declares.
    /// </summary>
    public static string Of(AuthorizeDefault fallback, params ActionGate?[] gates)
    {
        var anyone = false;
        var judging = new List<string>();
        foreach (var gate in gates)
        {
            if (gate is null || gate.IsOpen) continue;
            if (gate.AnyOf.Any(bag => bag.Anyone)) anyone = true;
            else judging.Add(AccessGateEvaluator.Describe(gate));
        }

        if (judging.Count > 0) return string.Join(" and ", judging);
        return !anyone && fallback == AuthorizeDefault.Forbid ? Closed : KoanExposure.OpenGate;
    }
}
