using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Security.Claims;
using Koan.Web.Hooks;

namespace Koan.Web.Authorization;

/// <summary>
/// SEC-0004 (§A) — the authority for one action: an OR-list of <see cref="AccessBag"/> bags (disjunctive normal
/// form). <see cref="Open"/> (the empty list) is the allow-by-default case — an unspecified action is open.
/// </summary>
public sealed record ActionGate(IReadOnlyList<AccessBag> AnyOf)
{
    /// <summary>The open action — no bags, so the gate defers (allow-by-default).</summary>
    public static readonly ActionGate Open = new(Array.Empty<AccessBag>());

    /// <summary>SEC-0046 — the closed action: one bag no principal satisfies (<see cref="AccessBag.Never"/>). The evaluator
    /// forbids it, <see cref="AccessGateEvaluator.Describe"/> states it as <see cref="ExposureGate.Closed"/>, and no
    /// <c>AgentGrant</c> unlocks it. A framework or tenant-exempt Entity that declares no access compiles to it.</summary>
    public static readonly ActionGate Closed = new([AccessBag.Never]);

    /// <summary>True when no bag is declared — the action is open and the provider defers.</summary>
    public bool IsOpen => AnyOf.Count == 0;

    /// <summary>True when every bag is unsatisfiable, so no principal and no grant can pass.</summary>
    public bool IsClosed => AnyOf.Count > 0 && AnyOf.All(bag => bag.IsUnsatisfiable);

    /// <summary>
    /// Coarse (no-row) evaluation: ergonomic delegate to <see cref="AccessGateEvaluator.Evaluate(ActionGate, System.Security.Claims.ClaimsPrincipal, bool)"/>. At the gate an
    /// <c>owner</c> term degrades to <paramref name="ownerSatisfied"/> (the caller passes
    /// <c>principal.Identity.IsAuthenticated</c>). Slice B adds a row-bound overload that computes ownership from a
    /// loaded row, reusing the same bag logic.
    /// </summary>
    public AuthorizeDecision Evaluate(ClaimsPrincipal principal, bool ownerSatisfied = false)
        => AccessGateEvaluator.Evaluate(this, principal, ownerSatisfied);
}

/// <summary>
/// SEC-0004 (§A) — the whole-entity gate: a map from action verb (read/write/remove and, later, custom verbs) to
/// the <see cref="ActionGate"/> for that action. Immutable; produced once by <c>AccessGateCache</c> from the
/// <c>[Access]</c> attribute, lowered legacy floor attributes, and (Slice B) an <c>EntityAccess&lt;T&gt;</c>
/// realization, then evaluated per request.
/// </summary>
public sealed record AccessGate(
    IReadOnlyDictionary<string, ActionGate> ByAction,
    IReadOnlyDictionary<string, ActionGate> Custom)
{
    /// <summary>Every action open — the no-declaration entity (allow-by-default). Read-only backing so the shared
    /// singleton cannot be mutated via a downcast.</summary>
    public static readonly AccessGate Open = new(
        new ReadOnlyDictionary<string, ActionGate>(new Dictionary<string, ActionGate>(StringComparer.OrdinalIgnoreCase)),
        new ReadOnlyDictionary<string, ActionGate>(new Dictionary<string, ActionGate>(StringComparer.OrdinalIgnoreCase)));

    /// <summary>SEC-0046 — every action closed, including any action no entry names: the gate of a framework or
    /// tenant-exempt Entity that declares no access of its own. An application opens such an Entity by writing an
    /// <c>EntityAccess&lt;T&gt;</c> realization for it.</summary>
    public static readonly AccessGate Closed = new(
        new ReadOnlyDictionary<string, ActionGate>(new Dictionary<string, ActionGate>(StringComparer.OrdinalIgnoreCase)
        {
            [EntityAuthorizeActions.Read] = ActionGate.Closed,
            [EntityAuthorizeActions.Write] = ActionGate.Closed,
            [EntityAuthorizeActions.Remove] = ActionGate.Closed,
        }),
        new ReadOnlyDictionary<string, ActionGate>(new Dictionary<string, ActionGate>(StringComparer.OrdinalIgnoreCase)))
    {
        Otherwise = ActionGate.Closed,
    };

    /// <summary>The gate of an action neither map names: <see cref="ActionGate.Open"/>, except on <see cref="Closed"/>.</summary>
    public ActionGate Otherwise { get; init; } = ActionGate.Open;

    /// <summary>The gate for <paramref name="action"/> — a declared per-action gate, then a custom verb gate, else
    /// <see cref="Otherwise"/>. <c>Custom</c> is empty in Slice A; custom projection verbs register there in
    /// later slices with zero schema churn.</summary>
    public ActionGate For(string action)
        => ByAction.TryGetValue(action, out var g) ? g
         : Custom.TryGetValue(action, out var c) ? c
         : Otherwise;
}
