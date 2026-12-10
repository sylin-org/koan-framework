using System.Security.Claims;
using Koan.Core.Security;

namespace Koan.Identity.Roles;

/// <summary>
/// The operator plane over <see cref="RoleCollection"/>: the one owner of the role hierarchy for a caller acting on
/// behalf of people. An operator may grant, change or revoke only a role their own roles manage
/// (<see cref="RoleCollection.Manages"/>), and may act only on a person whose current roles they manage; anything else
/// is refused with <see cref="UnauthorizedAccessException"/> before any write. A role the caller defines that does not
/// exist yet is placed directly below their highest role, or at the top when they administer. Application code that
/// holds no caller (seeding, jobs) uses <see cref="RoleCollection"/> directly; every route an operator reaches goes
/// through here.
/// </summary>
public sealed class RoleAdministration(RoleCollection roles)
{
    public async Task<Role> Define(ClaimsPrincipal caller, string roleKey, string name, IEnumerable<string>? permissions,
        IReadOnlyDictionary<string, string>? metadata, CancellationToken ct = default)
    {
        var bag = await CallerBag(caller, ct);
        roleKey = RoleContract.Require(roleKey, nameof(roleKey));
        int? position = null;
        if (await roles.Get(roleKey, ct) is null)
        {
            // A new role goes where the caller can manage it: directly below their highest role (the top for an administrator).
            if (!bag.Administers && !RoleContract.IsImplicitRole(roleKey)) position = bag.Highest;
            if (!await roles.Manages(bag, roleKey, position, ct)) throw Unmanaged(roleKey);
        }
        else await RequireRole(bag, roleKey, ct);

        return await roles.Define(roleKey, name, permissions, metadata, position, ct);
    }

    public async Task<Role> Update(ClaimsPrincipal caller, string roleKey, string name, IEnumerable<string> permissions,
        IReadOnlyDictionary<string, string>? metadata, CancellationToken ct = default)
    {
        await RequireRole(await CallerBag(caller, ct), roleKey, ct);
        return await roles.Update(roleKey, name, permissions, metadata, ct);
    }

    public async Task<bool> Delete(ClaimsPrincipal caller, string roleKey, CancellationToken ct = default)
    {
        await RequireRole(await CallerBag(caller, ct), roleKey, ct);
        return await roles.Delete(roleKey, ct);
    }

    public async Task<RoleMember> Add(ClaimsPrincipal caller, string roleKey, string personId, CancellationToken ct = default)
    {
        var bag = await CallerBag(caller, ct);
        await RequireRole(bag, roleKey, ct);
        await RequirePerson(bag, personId, ct);
        return await roles.Add(roleKey, personId, ct);
    }

    public async Task<bool> Remove(ClaimsPrincipal caller, string roleKey, string personId, CancellationToken ct = default)
    {
        var bag = await CallerBag(caller, ct);
        await RequireRole(bag, roleKey, ct);
        await RequirePerson(bag, personId, ct);
        return await roles.Remove(roleKey, personId, ct);
    }

    public async Task<PermissionOverwrite> Overwrite(ClaimsPrincipal caller, string resourceId, OverwriteSubjectKind subjectKind,
        string subjectId, IEnumerable<string> allow, IEnumerable<string> deny, DateTimeOffset? expiresAt = null, CancellationToken ct = default)
    {
        await RequireSubject(await CallerBag(caller, ct), subjectKind, subjectId, ct);
        return await roles.Overwrite(resourceId, subjectKind, subjectId, allow, deny, expiresAt, ct);
    }

    public async Task<bool> RemoveOverwrite(ClaimsPrincipal caller, string resourceId, OverwriteSubjectKind subjectKind,
        string subjectId, CancellationToken ct = default)
    {
        await RequireSubject(await CallerBag(caller, ct), subjectKind, subjectId, ct);
        return await roles.RemoveOverwrite(resourceId, subjectKind, subjectId, ct);
    }

    private async Task<RoleBag> CallerBag(ClaimsPrincipal caller, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var person = AuthSubject.Id(caller);
        if (string.IsNullOrWhiteSpace(person))
            throw new UnauthorizedAccessException("The caller has no stable subject, so no role they hold can be checked against the role hierarchy.");
        return await roles.Bag(person, true, ct);
    }

    /// <summary>The caller manages the role, or the role does not exist and there is nothing to change (the write reports that).</summary>
    private async Task RequireRole(RoleBag bag, string roleKey, CancellationToken ct)
    {
        roleKey = RoleContract.Require(roleKey, nameof(roleKey));
        if (!RoleContract.IsImplicitRole(roleKey) && await roles.Get(roleKey, ct) is null) return;
        if (!await roles.Manages(bag, roleKey, null, ct)) throw Unmanaged(roleKey);
    }

    /// <summary>Every role the person holds is one the caller manages.</summary>
    private async Task RequirePerson(RoleBag bag, string personId, CancellationToken ct)
    {
        foreach (var held in await roles.ForPerson(personId, ct))
        {
            if (!bag.Manages(held))
                throw new UnauthorizedAccessException(
                    $"Person '{personId}' holds role '{held.Key}', which is not below your highest role, so you cannot act on them. " +
                    "An operator acts only on people whose roles they manage; ask someone whose role stands above it.");
        }
    }

    private Task RequireSubject(RoleBag bag, OverwriteSubjectKind subjectKind, string subjectId, CancellationToken ct)
        => subjectKind == OverwriteSubjectKind.Role ? RequireRole(bag, subjectId, ct) : RequirePerson(bag, subjectId, ct);

    private static UnauthorizedAccessException Unmanaged(string roleKey) => new(
        $"Role '{roleKey}' is not below your highest role, so you cannot grant, change or revoke it. " +
        "An operator manages only roles below their own highest role; ask someone whose role stands above it.");
}
