using System.ComponentModel;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;
using Koan.AI;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Data.AI.Attributes;
using Koan.Data.Core;
using Koan.Data.Core.Relationships;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Media;
using Koan.Media.Web.Routing;
using Koan.Storage;
using Microsoft.Extensions.Logging;

namespace SnapVault.Models;

/// <summary>
/// One stored photo original plus its capture, organization, enrichment, and studio-interaction metadata.
/// </summary>
[StorageBinding(Profile = "cold", Container = "photos")]
// Stored and query embeddings must use the same vector space.
[Embedding(
    Policy = EmbeddingPolicy.AllStrings,
    Async = true,
    MaxTokens = 8191,
    Version = 2,
    Model = "nomic-embed-text",
    Exclude = ["EventId", "InferredStyleId"])]
public class PhotoAsset : MediaEntity, IConfiguredEntity
{
    // Event relationship
    [Parent(typeof(Event))]
    public string EventId { get; set; } = "";
    public DateTime UploadedAt { get; set; } = DateTime.UtcNow;
    public DateTime? CapturedAt { get; set; } // From EXIF

    // Original file metadata
    public string OriginalFileName { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }

    // EXIF metadata
    public string? CameraModel { get; set; }
    public string? LensModel { get; set; }
    public string? FocalLength { get; set; }
    public string? Aperture { get; set; }
    public string? ShutterSpeed { get; set; }
    public int? ISO { get; set; }
    public GpsCoordinates? Location { get; set; }

    // AI-generated metadata
    public List<string> DetectedObjects { get; set; } = new();
    public string MoodDescription { get; set; } = "";
    public List<string> AutoTags { get; set; } = new();
    public AiAnalysis? AiAnalysis { get; set; } // Structured AI analysis (tags, summary, facts)

    // Smart-mode classification cache. Callers name the parent type because PhotoAsset has two parents.
    [Parent(typeof(AnalysisStyle))]
    public string? InferredStyleId { get; set; } // FK to AnalysisStyle (detected style)
    public DateTime? InferredAt { get; set; } // When classification was performed

    // Koan recognizes float[] as the semantic-search vector.
    public float[]? Embedding { get; set; }

    // User interactions
    public int ViewCount { get; set; }
    public bool IsFavorite { get; set; }
    public int Rating { get; set; } // 0-5 stars

    // Processing
    public ProcessingStatus ProcessingStatus { get; set; } = ProcessingStatus.Pending;

    [NotMapped, JsonIgnore, EmbeddingIgnore]
    public string FileName => OriginalFileName;

    [NotMapped, JsonIgnore, EmbeddingIgnore]
    public string AiSummary => !string.IsNullOrWhiteSpace(AiAnalysis?.Summary)
        ? AiAnalysis.Summary
        : !string.IsNullOrWhiteSpace(MoodDescription)
            ? MoodDescription
            : OriginalFileName;

    internal void AttachSource(string sourceMediaId, string relationshipType)
    {
        SourceMediaId = sourceMediaId;
        RelationshipType = relationshipType;
    }

    /// <summary>
    /// Structural delete cleanup: reclaims stored original blob, evicts cached recipe renders and vector index
    /// entry, and prunes this photo id from any collection's membership across every delete path.
    /// </summary>
    public static void Configure()
    {
        PhotoAsset.Lifecycle.AfterRemove(async ctx =>
        {
            var logger = AppHost.Current?.GetService(typeof(ILoggerFactory)) is ILoggerFactory factory
                ? factory.CreateLogger("SnapVault.PhotoAsset")
                : null;
            var photoId = ctx.Current.Id;
            var ct = ctx.CancellationToken;

            if (!string.IsNullOrEmpty(ctx.Current.Key))
            {
                try { await ctx.Current.Delete(ct); }
                catch (Exception ex) { logger?.LogWarning(ex, "Failed to delete original blob for removed photo {PhotoId}", photoId); }
            }

            if (Vector<PhotoAsset>.IsAvailable)
            {
                try { await Vector<PhotoAsset>.Delete(photoId, ct); }
                catch (Exception ex) { logger?.LogWarning(ex, "Failed to delete vector entry for removed photo {PhotoId}", photoId); }
            }

            try
            {
                var derivations = await MediaDerivation.Query(d => d.SourceMediaId == photoId, ct);
                foreach (var derivation in derivations)
                {
                    try
                    {
                        try { await derivation.Delete(ct); } catch { /* blob may already be absent */ }
                        await derivation.Remove(ct);
                    }
                    catch (Exception ex)
                    {
                        logger?.LogWarning(ex, "Failed to evict cached render {DerivationId} for deleted photo {PhotoId}", derivation.Id, photoId);
                    }
                }
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "Failed to enumerate cached renders for deleted photo {PhotoId}", photoId);
            }

            try
            {
                var collections = await Collection.All(ct);
                foreach (var collection in collections)
                {
                    if (!collection.PhotoIds.Remove(photoId)) continue;
                    collection.UpdatedAt = DateTime.UtcNow;
                    try { await collection.Save(ct); }
                    catch (Exception ex) { logger?.LogWarning(ex, "Failed to prune collection {CollectionId} after deleting photo {PhotoId}", collection.Id, photoId); }
                }
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "Failed to enumerate collections after deleting photo {PhotoId}", photoId);
            }
        });
    }
}

public sealed record PhotoFact(
    [property: Description("Lowercase fact key (e.g., type, style, composition, lighting, setting, mood, subject 1)")] string Key,
    [property: Description("Concrete lowercase values for this fact")] IReadOnlyList<string> Values);

[Prompt("Analyze the image clearly and concisely. Return concrete tags, a single-sentence description, mood, detected objects, dominant colors, and lowercase structured facts.")]
public sealed record PhotoCritique(
    [property: Description("Single concise sentence (20-60 words) describing subject, setting, lighting, and aesthetic cues")] string Description,
    [property: Description("6-10 lowercase hyphenated searchable keywords")] IReadOnlyList<string> Tags,
    [property: Description("Overall emotional mood or atmosphere")] string Mood,
    [property: Description("Distinct visible subjects or objects")] IReadOnlyList<string> DetectedObjects,
    [property: Description("Dominant colors visible in the frame")] IReadOnlyList<string> DominantColors,
    [property: Description("Structured lowercase facts about the image")] IReadOnlyList<PhotoFact> Facts);

[Prompt("Artistic editorial restyle of {FileName}: {AiSummary}")]
public sealed class PhotoRestyle : AiImage<PhotoAsset>;

public class GpsCoordinates
{
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public double? Altitude { get; set; }
}
