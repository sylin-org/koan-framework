using System.ComponentModel.DataAnnotations;

namespace SnapVault.Controllers;

// Request bodies for the studio mutation surface. Property names are PascalCase; Koan.Web's
// System.Text.Json camelCase policy serializes/binds them as camelCase, matching the SPA contract
// (e.g. { photoIds, isFavorite }).

/// <summary>Set a photo's rating from zero to five.</summary>
public class RateRequest
{
    [Range(0, 5)]
    public int Rating { get; set; }
}

/// <summary>Apply one favorite state to a set of photos.</summary>
public class BulkPhotoRequest
{
    public List<string> PhotoIds { get; set; } = new();
    public bool IsFavorite { get; set; }
}

/// <summary>Request another analysis, optionally with a named style.</summary>
public class RegenerateAIAnalysisRequest
{
    public string? AnalysisStyleId { get; set; }
}

/// <summary>Rename a collection.</summary>
public class RenameCollectionRequest
{
    [Required]
    public string? Name { get; set; }
}

/// <summary>Add or remove a set of photos from a collection.</summary>
public class CollectionPhotosRequest
{
    public List<string> PhotoIds { get; set; } = new();
}

/// <summary>A guest's proofing mark on one photo; null values preserve existing choices.</summary>
public class ProofMarkRequest
{
    public bool? Favorite { get; set; }
    public int? Rating { get; set; }
    public bool? Selected { get; set; }
    public string? Comment { get; set; }
}

/// <summary>Grant a known durable person access to one event as a proofer or viewer.</summary>
public class GalleryGrantRequest
{
    public string EventId { get; set; } = "";
    public string IdentityId { get; set; } = "";
    public string? Role { get; set; }
}
