namespace Koan.Media;

/// <summary>
/// Optional formatter registered by <c>Koan.Media.Web</c> to build routed fallback URLs for
/// <see cref="MediaEntity"/> instances when presigned URLs are unavailable or a transform recipe is requested.
/// </summary>
public interface IMediaUrlFormatter
{
    /// <summary>Formats the relative URL for <paramref name="entityType"/>, <paramref name="id"/>, and optional <paramref name="recipe"/>.</summary>
    Uri FormatUrl(Type entityType, string id, string? recipe = null);
}
