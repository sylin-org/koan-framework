using Koan.Data.Core.Model;

namespace SnapVault.Models;

/// <summary>
/// User-created photo collection using Active Record pattern.
/// Photos belong to multiple collections (many-to-many via PhotoIds array).
///
/// Multi-tenant: this entity carries no owner/tenant field. Referencing Koan.Tenancy isolates it
/// automatically by the ambient tenant via the invisible <c>__koan_tenant</c> discriminator.
/// </summary>
public class Collection : Entity
{
    public string Name { get; set; } = "";
    public List<string> PhotoIds { get; set; } = new();
    public string? CoverPhotoId { get; set; }
    public int SortOrder { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public int PhotoCount => PhotoIds.Count;
}
