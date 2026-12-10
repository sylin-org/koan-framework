using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging;

namespace Koan.Web.Authorization;

/// <summary>
/// SEC-0004 — compiles and caches the per-entity <see cref="AccessGate"/>. The gate provider consumes this so the
/// request path is a dictionary lookup + a pure evaluator call; reflection/parse/lowering happens once.
/// </summary>
public interface IAccessGateCache
{
    /// <summary>The compiled gate for <paramref name="entityType"/> (<see cref="AccessGate.Open"/> when the entity
    /// declares neither <c>[Access]</c> nor a legacy floor attribute — allow-by-default; <see cref="AccessGate.Closed"/>
    /// instead for a framework or tenant-exempt Entity that declares nothing and has no realization, SEC-0046).</summary>
    AccessGate GetOrCompile(Type entityType);

    /// <summary>Principal-independent read/write gates declared on a property.</summary>
    AccessGate GetOrCompile(PropertyInfo property);

    /// <summary>The gate of a custom verb: what it declares and what its class declares, both (ARCH-0141).</summary>
    AccessGate GetOrCompile(MethodInfo verb);
}

/// <summary>
/// SEC-0004 — the default <see cref="IAccessGateCache"/>. Lazily compiles on first sight (thread-safe), so the
/// provider works WITHOUT a hard dependency on the higher <c>Koan.Web.Extensions</c>/<c>Koan.Mcp</c> discovery; the
/// boot-time <see cref="AccessGateRegistrar"/> forces all parse errors early when that discovery is present.
/// Compilation merges three sources by precedence: an explicit <c>[Access]</c> per-action value &gt;
/// <c>[Access(all:)]</c> (resolved in the parser) &gt; lowered legacy floor sugar &gt; open, or closed for a framework or
/// tenant-exempt Entity (SEC-0046). SEC-0047: the declarations are the Entity family root's, and every type-level
/// declaration up the root's base chain holds — <c>[Access]</c> and floor sugar alike, each type read on its own, strictest
/// wins per action — so a root's <c>[AllowAnonymous]</c> or <c>[Access]</c> never opens what a base type closes; a
/// variant's gate is its root's.
/// </summary>
public sealed class AccessGateCache : IAccessGateCache
{
    private static readonly string[] Actions =
        { EntityAuthorizeActions.Read, EntityAuthorizeActions.Write, EntityAuthorizeActions.Remove };

    private readonly ConcurrentDictionary<Type, AccessGate> _cache = new();
    private readonly ConcurrentDictionary<PropertyInfo, AccessGate> _members = new();
    private readonly ConcurrentDictionary<MethodInfo, AccessGate> _verbs = new();
    private readonly ILogger<AccessGateCache>? _logger;
    private readonly Func<Type, Type?>? _realizationFor;

    private readonly IReadOnlySet<Type> _controllerFloors;

    /// <param name="controllerFloors">The entities whose controller declares a bare <c>[Authorize]</c> (SEC-0043,
    /// <see cref="AccessGateRegistrar.Validate(EntityAccessRegistry)"/>), lowered here as "authenticated" for the actions the Entity does not declare.</param>
    public AccessGateCache(ILogger<AccessGateCache>? logger = null, Func<Type, Type?>? realizationFor = null, IReadOnlySet<Type>? controllerFloors = null)
    {
        _logger = logger;
        _realizationFor = realizationFor;
        _controllerFloors = controllerFloors ?? new HashSet<Type>();
    }

    public AccessGate GetOrCompile(Type entityType) => _cache.GetOrAdd(entityType, Compile1);

    public AccessGate GetOrCompile(PropertyInfo property) => _members.GetOrAdd(property, Compile);

    public AccessGate GetOrCompile(MethodInfo verb) => _verbs.GetOrAdd(verb, Compile);

    /// <summary>Compile a custom verb's <c>[Access]</c> and <c>[RequireScope]</c>, on it and on the class it is reached through, which for an
    /// inherited action is the derived controller. Every declaration must hold, as ASP.NET treats <c>[Authorize]</c>, which stays ASP.NET's. A verb has no row,
    /// so an <c>owner</c> term means what it means at the coarse gate.</summary>
    public static AccessGate Compile(MethodInfo verb)
    {
        var gate = AccessGate.Open;
        var members = new List<MemberInfo>(3);
        if (verb.ReflectedType is { } owner)
        {
            members.Add(owner);
            if (Controllers.CommandEndpointRegistry.CommandTypeOf(owner) is { } commandType)
            {
                members.Add(commandType);
            }
        }
        members.Add(verb);

        foreach (var member in members)
        {
            if (member.GetCustomAttribute<AccessAttribute>(inherit: true) is { } access)
                gate = Both(gate, AccessGateParser.Parse(member.Name, access.Read, access.Write, access.Remove, access.All));
            var scopes = member.GetCustomAttributes<RequireScopeAttribute>(inherit: true).SelectMany(scope => scope.Scopes)
                .Select(scope => (Grant)new Grant.Scope(scope)).ToArray();
            if (scopes.Length > 0)
                gate = Both(gate, EntityWide(new ActionGate([new AccessBag(Array.Empty<string>(), scopes, RequiresOwner: false, Anyone: false, Authenticated: true)])));
        }

        return gate;
    }

    private static AccessGate Both(AccessGate first, AccessGate second)
    {
        var byAction = new Dictionary<string, ActionGate>(StringComparer.OrdinalIgnoreCase);
        foreach (var action in Actions)
        {
            var (a, b) = (first.For(action), second.For(action));
            if (a.IsOpen && b.IsOpen) continue;
            byAction[action] = a.IsOpen ? b : b.IsOpen ? a : new ActionGate(a.AnyOf.SelectMany(x => b.AnyOf.Select(y => Both(x, y))).ToArray());
        }

        return new AccessGate(byAction, EmptyCustom());
    }

    private static AccessBag Both(AccessBag x, AccessBag y)
    {
        if (x.IsUnsatisfiable || y.IsUnsatisfiable) return AccessBag.Never;
        if (x.Anyone) return y;
        if (y.Anyone) return x;
        var grants = x.HasAllOf.Concat(y.HasAllOf).ToList();
        if (x.IsRolesAnyOf.Count > 0 && y.IsRolesAnyOf.Count > 0) grants.Add(new Grant.RoleAnyOf(y.IsRolesAnyOf));
        return new AccessBag(x.IsRolesAnyOf.Count > 0 ? x.IsRolesAnyOf : y.IsRolesAnyOf, grants,
            x.RequiresOwner || y.RequiresOwner, Anyone: false, x.Authenticated || y.Authenticated);
    }

    /// <summary>Compile a property declaration. Field removal and row ownership have no member meaning.</summary>
    public static AccessGate Compile(PropertyInfo property)
    {
        var access = property.GetCustomAttribute<AccessAttribute>(inherit: true);
        if (access is null) return AccessGate.Open;
        var name = $"{property.DeclaringType?.Name}.{property.Name}";
        if (access.Remove is not null)
            throw new AccessGateException($"[Access] on {name} cannot declare remove. Use write for property assignment and patch removal.");
        var gate = AccessGateParser.Parse(name, access.Read ?? access.All, access.Write ?? access.All, null, null);
        if (DeclaresOwner(gate))
            throw new AccessGateException($"[Access] on {name} cannot declare owner. Property gates use principal roles, scopes or claims.");
        return gate;
    }

    private AccessGate Compile1(Type entityType)
    {
        var realizationType = _realizationFor?.Invoke(entityType);
        AccessGate? realizationGate = null;
        if (realizationType is not null)
        {
            // The gate declaration is principal-INDEPENDENT (structure only), so a throwaway UNBOUND instance is
            // safe — the singleton cache must never hold the scoped per-request realization.
            var probe = (IEntityAccessRealization)Activator.CreateInstance(realizationType)!;
            realizationGate = probe.BuildGate();
            if (probe.IsCreateUnstamped())
            {
                _logger?.LogWarning(
                    "EntityAccess for {Entity} constrains Create with a Where but no Stamp — a Where on create is a " +
                    "no-op, so a forged owner is NOT overwritten. Use q.Stamp(o => o.OwnerField, CurrentUserId) on create.",
                    entityType.Name);
            }
        }

        var gate = Compile(entityType, realizationGate, _controllerFloors.Contains(entityType));

        // The owner-inert warning only applies when NO realization exists — with a realization, Constrain (Slice B)
        // makes `owner` honest at the row level, so the gate-time degrade is expected and silent.
        if (realizationType is null && DeclaresOwner(gate))
        {
            _logger?.LogWarning(
                "[Access] on {Entity} declares 'owner' but no EntityAccess realization is present — 'owner' " +
                "degrades to 'authenticated' (any signed-in principal passes the gate) and rows are not narrowed.",
                entityType.Name);
        }
        return gate;
    }

    /// <summary>Compile the gate for one entity type from <c>[Access]</c> + lowered legacy sugar (no realization;
    /// the unit-test entry point). Throws <see cref="AccessGateException"/> on a malformed <c>[Access]</c> value.</summary>
    public static AccessGate Compile(Type entityType) => Compile(entityType, realizationGate: null);

    /// <summary>Compile with precedence: realization gate (highest) &gt; the declared chain (per type, explicit
    /// <c>[Access]</c> and its <c>all</c> over that type's lowered floor; across types, strictest wins) &gt; a controller's
    /// bare <c>[Authorize]</c> &gt; open. SEC-0046: a framework or tenant-exempt Entity (<see cref="ClosedUnlessDeclared"/>)
    /// that declares none of its own — no realization, no <c>[Access]</c>, no floor on the Entity — compiles to
    /// <see cref="AccessGate.Closed"/> instead; a controller's bare <c>[Authorize]</c> does not count as its declaration.</summary>
    internal static AccessGate Compile(Type entityType, AccessGate? realizationGate, bool controllerFloor = false)
    {
        // SEC-0047: a family's declarations are its root's. A variant compiles its root's chain; one that declares its own
        // is refused here, which the registrar reports at boot with every other malformed declaration.
        var owner = DeclarationOwner(entityType);
        var declared = DeclaredChain(owner);

        if (realizationGate is null && declared is null && ClosedUnlessDeclared(entityType))
            return AccessGate.Closed;

        // A controller's bare [Authorize] fills what the Entity's chain does not name.
        var controller = controllerFloor
            ? EntityWide(new ActionGate([new AccessBag(Array.Empty<string>(), Array.Empty<Grant>(), RequiresOwner: false, Anyone: false, Authenticated: true)]))
            : null;

        if (realizationGate is null && declared is null && controller is null) return AccessGate.Open;

        var byAction = new Dictionary<string, ActionGate>(StringComparer.OrdinalIgnoreCase);
        foreach (var action in Actions)
        {
            if (realizationGate is not null && realizationGate.ByAction.TryGetValue(action, out var rg))
            {
                byAction[action] = rg; // realization (fluent) gate wins
            }
            else if (declared is not null && declared.ByAction.TryGetValue(action, out var ex))
            {
                byAction[action] = ex; // what the chain declares: each type's [Access] over its floor, strictest across types
            }
            else if (controller is not null && controller.ByAction.TryGetValue(action, out var lg))
            {
                byAction[action] = lg; // the controller's floor fills the unspecified actions
            }
            // else: open — leave the action out of the map
        }
        var custom = realizationGate is { Custom.Count: > 0 } ? realizationGate.Custom : EmptyCustom();
        return new AccessGate(byAction, custom);
    }

    /// <summary>
    /// SEC-0047 — the type whose declarations decide <paramref name="entityType"/>'s gate: an Entity family's root
    /// (<see cref="EntityDescriptor.RootType"/>), else the type itself. A type below its root that declares access of its
    /// own (<c>[Access]</c>, <c>[Authorize]</c>, <c>[AllowAnonymous]</c> or <c>[RequireScope]</c>) is refused: the
    /// family has one gate, and a declaration nothing reads must not look like it holds.
    /// </summary>
    internal static Type DeclarationOwner(Type entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        if (entityType.ContainsGenericParameters
            || !EntityDescriptor.TryFor(entityType, out var descriptor)
            || descriptor.RootType == entityType
            || !entityType.IsSubclassOf(descriptor.RootType))
            return entityType;

        var root = descriptor.RootType;
        for (var type = entityType; type is not null && type != root; type = type.BaseType)
        {
            if (OwnAccessDeclaration(type) is { } declared)
                throw new AccessGateException(
                    $"{declared} on {type.Name} is declared below its Entity family root {root.Name}: a family has one gate, " +
                    $"its root's, so the declaration would not hold for {entityType.Name}. Move it to {root.Name}, or narrow " +
                    $"the rows a caller reaches with an EntityAccess<{root.Name}> realization.");
        }

        return root;
    }

    // The access declaration a type makes itself, by name, or null.
    private static string? OwnAccessDeclaration(Type type)
        => type.IsDefined(typeof(AccessAttribute), inherit: false) ? "[Access]"
            : type.IsDefined(typeof(AuthorizeAttribute), inherit: false) ? "[Authorize]"
            : type.IsDefined(typeof(AllowAnonymousAttribute), inherit: false) ? "[AllowAnonymous]"
            : type.IsDefined(typeof(RequireScopeAttribute), inherit: false) ? "[RequireScope]"
            : null;

    // SEC-0047 — every type-level access declaration from the owner up its base chain, each read on its own type, combined
    // per action with Both(): strictest wins, so a type never opens what a type it derives from closes, whether either says
    // it with [Access] or with floor sugar ([AllowAnonymous], [Authorize], [RequireScope]). Null when no type declares any.
    private static AccessGate? DeclaredChain(Type owner)
    {
        AccessGate? gate = null;
        for (var type = owner; type is not null; type = type.BaseType)
        {
            if (TypeDeclaration(type) is not { } declared) continue;
            gate = gate is null ? declared : Both(gate, declared);
        }

        return gate;
    }

    // What one type declares itself: its [Access] (or its `all`) for the actions it names, its lowered floor sugar for the
    // rest. Within one type the explicit declaration takes precedence; across types nothing does (DeclaredChain).
    private static AccessGate? TypeDeclaration(Type type)
    {
        var floor = LowerLegacyFloor(type);
        if (type.GetCustomAttribute<AccessAttribute>(inherit: false) is not { } access) return floor;

        var explicitGate = AccessGateParser.Parse(type.Name, access.Read, access.Write, access.Remove, access.All);
        if (floor is null) return explicitGate;

        var byAction = new Dictionary<string, ActionGate>(StringComparer.OrdinalIgnoreCase);
        foreach (var action in Actions)
        {
            if (explicitGate.ByAction.TryGetValue(action, out var ex)) byAction[action] = ex;
            else if (floor.ByAction.TryGetValue(action, out var lg)) byAction[action] = lg;
        }

        return new AccessGate(byAction, EmptyCustom());
    }

    /// <summary>True when the gate uses an <c>owner</c> term. The registrar refuses the host when such an Entity has no
    /// realization to bind it (SEC-0046); a cache built without the registrar warns instead.</summary>
    public static bool DeclaresOwner(AccessGate gate)
        => gate.ByAction.Values.Concat(gate.Custom.Values).Any(g => g.AnyOf.Any(b => b.RequiresOwner));

    /// <summary>SEC-0046 — an Entity whose undeclared actions are closed rather than open: one a Koan package owns as
    /// infrastructure (<c>[FrameworkEntity]</c> on the type or any base type) or one that opts out of every ambient axis
    /// (<see cref="IAmbientExempt"/>, inherited), whose rows no tenant boundary narrows.</summary>
    /// <remarks>Both halves read the type itself, never its descriptor: a descriptor the data layer refuses to build
    /// (<see cref="EntityDescriptor.TryFor"/> answers false) must not turn a framework Entity open. The framework half
    /// walks the base chain because <c>[FrameworkEntity]</c> is not inherited (its storage shield stays the type's own,
    /// DATA-0183), while exposure is closed for a type derived from a framework Entity too.</remarks>
    public static bool ClosedUnlessDeclared(Type entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        if (typeof(IAmbientExempt).IsAssignableFrom(entityType)) return true;
        for (var type = entityType; type is not null; type = type.BaseType)
        {
            if (type.IsDefined(typeof(FrameworkEntityAttribute), inherit: false)) return true;
        }
        return false;
    }

    // Lower the [AllowAnonymous] / [Authorize] / [Authorize(Roles=)] / [RequireScope] ONE type declares itself (inherit:
    // false; DeclaredChain combines the types) into ONE entity-wide ActionGate applied to read+write+remove — exactly
    // reproducing EntityFloorAuthorizationProvider's prior decision matrix for that type.
    // SEC-0012: an [Authorize] the gate cannot express (a named policy other than scope:<x>, or authentication
    // schemes) is refused, never lowered to "any authenticated principal".
    internal static AccessGate? LowerLegacyFloor(Type entityType)
    {
        // [AllowAnonymous] opens what this type declares (mirrors ASP.NET precedence within one declaration): an Anyone
        // BAG (not an open action) so the evaluator returns a concrete Allow even when unauthenticated. It never opens
        // what a base type closes: Both(Anyone, x) is x (SEC-0047).
        if (entityType.IsDefined(typeof(AllowAnonymousAttribute), inherit: false))
        {
            return EntityWide(new ActionGate(new[] { AccessBag.AnyoneBag }));
        }

        var authorize = entityType.GetCustomAttributes<AuthorizeAttribute>(inherit: false).ToArray();
        var requireScopes = entityType.GetCustomAttributes<RequireScopeAttribute>(inherit: false).ToArray();
        if (authorize.Length == 0 && requireScopes.Length == 0) return null;

        var grants = new List<Grant>();
        var policyScopes = authorize.Select(a => PolicyScope(entityType, a)).OfType<string>().ToList();

        // [Authorize(Roles="a,b")] — roles within one attribute are any-of; ACROSS attributes they AND. The first
        // role-set is the bag's IsRolesAnyOf; each additional becomes a RoleAnyOf grant (AND-evaluated, OR-internal).
        var roleSets = authorize
            .Where(a => !string.IsNullOrWhiteSpace(a.Roles))
            .Select(a => (IReadOnlyList<string>)a.Roles!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Where(r => r.Count > 0)
            .ToList();

        IReadOnlyList<string> isRolesAnyOf = Array.Empty<string>();
        for (var i = 0; i < roleSets.Count; i++)
        {
            if (i == 0) isRolesAnyOf = roleSets[0];
            else grants.Add(new Grant.RoleAnyOf(roleSets[i]));
        }

        // [RequireScope("x","y")] (stacked) — all scopes required (AND), distinct.
        foreach (var scope in requireScopes
                     .SelectMany(a => a.Scopes)
                     .Concat(policyScopes)
                     .Where(s => !string.IsNullOrWhiteSpace(s))
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            grants.Add(new Grant.Scope(scope));
        }

        var bag = new AccessBag(isRolesAnyOf, grants, RequiresOwner: false, Anyone: false, Authenticated: true);
        return EntityWide(new ActionGate(new[] { bag }));
    }

    // The scope a [Authorize(Policy = "scope:<x>")] names, or null for an attribute without a policy. Any other
    // policy, and any AuthenticationSchemes, is a requirement only ASP.NET could evaluate, and nothing evaluates
    // entity attributes as endpoint metadata, so it would silently become "authenticated" on REST and MCP.
    private static string? PolicyScope(Type entityType, AuthorizeAttribute authorize)
    {
        if (!string.IsNullOrWhiteSpace(authorize.AuthenticationSchemes))
            throw Unexpressible(entityType, $"AuthenticationSchemes = \"{authorize.AuthenticationSchemes}\"");
        var policy = authorize.Policy?.Trim();
        if (string.IsNullOrEmpty(policy)) return null;
        const string prefix = Infrastructure.KoanWebConstants.Authorization.ScopePolicyPrefix;
        if (policy.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && policy.Length > prefix.Length)
            return policy[prefix.Length..].Trim();
        throw Unexpressible(entityType, $"Policy = \"{policy}\"");
    }

    private static AccessGateException Unexpressible(Type entityType, string declared)
        => new($"[Authorize({declared})] on {entityType.Name} cannot be enforced by the entity gate: REST and MCP would " +
               "admit any authenticated caller. Declare the requirement with [Access(...)] (for example " +
               "[Access(all: \"is:admin\")]), [RequireScope(...)], [Authorize(Policy = \"scope:<scope>\")], or an " +
               $"EntityAccess<{entityType.Name}> realization, and keep named policies and schemes on controllers.");

    private static AccessGate EntityWide(ActionGate gate)
    {
        var byAction = new Dictionary<string, ActionGate>(StringComparer.OrdinalIgnoreCase)
        {
            [EntityAuthorizeActions.Read] = gate,
            [EntityAuthorizeActions.Write] = gate,
            [EntityAuthorizeActions.Remove] = gate,
        };
        return new AccessGate(byAction, EmptyCustom());
    }

    private static IReadOnlyDictionary<string, ActionGate> EmptyCustom()
        => new Dictionary<string, ActionGate>(StringComparer.OrdinalIgnoreCase);
}
