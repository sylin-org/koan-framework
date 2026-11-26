using System.Text.Json;
using Koan.Core.Json;
using Koan.Identity.Impersonation;
using Koan.Identity.Roles;

namespace Koan.Identity.Audit;

/// <summary>One owner for the audit snapshot privacy posture selected by <see cref="IdentityOptions"/>.</summary>
internal static class IdentityAuditSnapshot
{
    public static string? Serialize(object? entity, IdentityAuditSnapshotMode mode) => entity switch
    {
        null => null,
        ExternalIdentityLink link when mode == IdentityAuditSnapshotMode.Full => JsonSerializer.Serialize(new
        {
            link.Id,
            link.IdentityId,
            link.Provider,
            link.ProviderKeyHash,
            link.CreatedAt,
            ClaimsJson = link.ClaimsJson is null ? null : "[redacted]",
        }, KoanJson.WireOptions),
        _ when mode == IdentityAuditSnapshotMode.Full => JsonSerializer.Serialize(entity, entity.GetType(), KoanJson.WireOptions),
        Identity person => JsonSerializer.Serialize(new
        {
            Status = person.Status.ToString(),
            person.CreatedAt,
            person.UpdatedAt,
        }, KoanJson.WireOptions),
        IdentityEmail email => JsonSerializer.Serialize(new
        {
            email.Verified,
            email.Primary,
            email.CreatedAt,
        }, KoanJson.WireOptions),
        ExternalIdentityLink link => JsonSerializer.Serialize(new
        {
            link.Provider,
            link.CreatedAt,
            HasProviderClaims = link.ClaimsJson is not null,
        }, KoanJson.WireOptions),
        Session session => JsonSerializer.Serialize(new
        {
            session.Revoked,
            session.RevokedAt,
            session.FirstSeen,
            session.LastActive,
        }, KoanJson.WireOptions),
        Role role => JsonSerializer.Serialize(new
        {
            role.Key, role.Name, role.Position, Permissions = role.Permissions.Count, Metadata = role.Metadata.Keys.Order(), role.UpdatedAt,
        }, KoanJson.WireOptions),
        RoleMember member => JsonSerializer.Serialize(new
        {
            member.RoleKey,
            member.AddedAt,
        }, KoanJson.WireOptions),
        PermissionOverwrite overwrite => JsonSerializer.Serialize(new
        {
            overwrite.ResourceId,
            SubjectKind = overwrite.SubjectKind.ToString(),
            Role = overwrite.SubjectKind == OverwriteSubjectKind.Role ? overwrite.SubjectId : null,
            overwrite.Allow,
            overwrite.Deny,
            overwrite.ExpiresAt,
            overwrite.UpdatedAt,
        }, KoanJson.WireOptions),
        ImpersonationGrant grant => JsonSerializer.Serialize(new
        {
            grant.ApprovedAt,
            grant.ExpiresAt,
            grant.Revoked,
            grant.RequestedAt,
        }, KoanJson.WireOptions),
        _ => JsonSerializer.Serialize(new { Entity = entity.GetType().Name }, KoanJson.WireOptions),
    };
}
