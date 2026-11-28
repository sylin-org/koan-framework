using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.AI.Attributes;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Relationships;
using Koan.Data.Vector;
using Koan.Identity.Tenancy.Deprovisioning;
using Koan.Mcp;
using Koan.Media;
using Koan.Media.Abstractions.Recipes;
using Koan.Media.Web.Routing;
using Koan.Storage;
using Koan.Storage.Model;
using Koan.Tenancy;
using PersonIdentity = Koan.Identity.Identity;

namespace SnapVault.Domain;

public static class PhotoRecipes
{
    [MediaRecipe("gallery", Description = "1200px web view, JPEG")]
    public static MediaRecipe Gallery() => MediaRecipe.New().ResizeFit(1200, 1200).EncodeAs("jpeg");

    [MediaRecipe("masonry", Description = "300px masonry grid tile, JPEG")]
    public static MediaRecipe Masonry() => MediaRecipe.New().ResizeFit(300, 300).EncodeAs("jpeg");

    [MediaRecipe("retina", Description = "600px retina/4K grid tile, JPEG")]
    public static MediaRecipe Retina() => MediaRecipe.New().ResizeFit(600, 600).EncodeAs("jpeg");
}

public enum EventType
{
    Wedding,
    Corporate,
    Birthday,
    Graduation,
    Anniversary,
    DailyAuto,
    Other
}

public enum StorageTier
{
    Hot,
    Warm,
    Cold
}

public enum ProcessingStatus
{
    Pending,
    InProgress,
    Completed,
    Failed,
    PartialSuccess
}

[Mcp("Studio photo event", Name = "event")]
public class Event : Entity
{
    public string Name { get; set; } = "";
    public EventType Type { get; set; }
    public DateTime EventDate { get; set; }
    public string? ClientName { get; set; }
    public string? Location { get; set; }
    public string? Description { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public int PhotoCount { get; set; }
    public StorageTier CurrentTier { get; set; } = StorageTier.Hot;
    public ProcessingStatus ProcessingStatus { get; set; } = ProcessingStatus.Pending;
}

[Mcp("Curated photo collection", Name = "collection")]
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

[HostScoped]
public class AnalysisStyle : Entity
{
    public string Name { get; set; } = "";
    public string Icon { get; set; } = "🔍";
    public string Description { get; set; } = "";
    public int Priority { get; set; } = 99;
    public string? FocusInstructions { get; set; }
    public List<string> MandatoryFields { get; set; } = new();
    public List<string> EmphasisFields { get; set; } = new();
    public List<string> DeemphasizedFields { get; set; } = new();
    public bool IsSmartStyle { get; set; }
    public string? ClassificationKeywords { get; set; }
    public string? FullPromptOverride { get; set; }
    public bool IsSystemStyle { get; set; }
    public bool IsActive { get; set; } = true;
}

[StorageBinding(Profile = "cold", Container = "staging")]
public class UploadStaging : StorageEntity;

public class GpsCoordinates
{
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public double? Altitude { get; set; }
}

public class AiAnalysis
{
    [JsonPropertyName("tags")]
    public List<string> Tags { get; set; } = new();

    [JsonPropertyName("summary")]
    public string Summary { get; set; } = "";

    [JsonPropertyName("summaryLocked")]
    public bool SummaryLocked { get; set; }

    [JsonPropertyName("facts")]
    public Dictionary<string, string> Facts { get; set; } = new();

    [JsonPropertyName("lockedFactKeys")]
    public HashSet<string> LockedFactKeys { get; set; } = new();

    [JsonPropertyName("analysisStyle")]
    public string? AnalysisStyle { get; set; } = "smart";

    [JsonPropertyName("analyzedAt")]
    public DateTime? AnalyzedAt { get; set; }

    [JsonPropertyName("tokensUsed")]
    public int? TokensUsed { get; set; }

    public string ToEmbeddingText() => string.Join(
        ", ",
        new[]
        {
            Tags.Count > 0 ? string.Join(", ", Tags) : null,
            Summary
        }
        .Concat(Facts.Values)
        .Where(static s => !string.IsNullOrWhiteSpace(s)));
}

[StorageBinding(Profile = "cold", Container = "originals")]
[Embed("{OriginalFileName}. {MoodDescription}. {SearchKeywords}", Async = true, MaxTokens = 512, Version = 2)]
[Mcp("Studio photo asset", Name = "photo")]
public class PhotoAsset : MediaEntity, IConfiguredEntity
{
    [Parent<Event>]
    public string EventId { get; set; } = "";

    public DateTime UploadedAt { get; set; } = DateTime.UtcNow;
    public DateTime? CapturedAt { get; set; }
    [Searchable(Weight = 2.0)]
    public string OriginalFileName { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public string? CameraModel { get; set; }
    public string? LensModel { get; set; }
    public string? FocalLength { get; set; }
    public string? Aperture { get; set; }
    public string? ShutterSpeed { get; set; }
    public int? ISO { get; set; }
    public GpsCoordinates? Location { get; set; }
    public List<string> DetectedObjects { get; set; } = new();
    [Searchable(Weight = 1.5)]
    public string MoodDescription { get; set; } = "";
    public List<string> AutoTags { get; set; } = new();
    [Searchable]
    public string SearchKeywords { get; set; } = "";
    public AiAnalysis? AiAnalysis { get; set; }

    [Parent<AnalysisStyle>]
    public string? InferredStyleId { get; set; }

    public DateTime? InferredAt { get; set; }
    public int ViewCount { get; set; }
    public bool IsFavorite { get; set; }
    public int Rating { get; set; }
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
        => (SourceMediaId, RelationshipType) = (sourceMediaId, relationshipType);

    public void SyncSearchKeywords()
        => SearchKeywords = string.Join(
            ", ",
            new[] { OriginalFileName, MoodDescription }
                .Concat(AutoTags)
                .Concat(DetectedObjects)
                .Concat(AiAnalysis?.Tags ?? [])
                .Concat(AiAnalysis?.Facts.Values ?? Enumerable.Empty<string>())
                .Append(AiAnalysis?.Summary ?? "")
                .Where(static s => !string.IsNullOrWhiteSpace(s))
                .Select(static s => s.Trim().ToLowerInvariant())
                .Distinct(StringComparer.Ordinal));

    public static void Configure() => PhotoAsset.Lifecycle.AfterRemove(async ctx =>
    {
        var logger = (AppHost.Current?.GetService(typeof(ILoggerFactory)) as ILoggerFactory)?.CreateLogger("SnapVault.PhotoAsset");
        var (id, ct) = (ctx.Current.Id, ctx.CancellationToken);

        async Task Try(Func<Task> op, string what)
        {
            try
            {
                await op();
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "AfterRemove ({What}) failed for {PhotoId}", what, id);
            }
        }

        if (Vector<PhotoAsset>.IsAvailable)
        {
            await Try(() => Vector<PhotoAsset>.Delete(id, ct), "vector");
        }

        await Try(async () =>
        {
            foreach (var c in await Collection.All(ct))
            {
                if (c.PhotoIds.Remove(id))
                {
                    c.UpdatedAt = DateTime.UtcNow;
                    await c.Save(ct);
                }
            }
        }, "collections");
    });
}

public record PhotoSetDefinition
{
    public string Context { get; init; } = "all-photos";
    public string? SearchQuery { get; init; }
    public double? SearchAlpha { get; init; }
    public string? CollectionId { get; init; }
    public string? EventId { get; init; }
    public string SortBy { get; init; } = "capturedAt";
    public string SortOrder { get; init; } = "desc";
}

public record PhotoSetQueryRequest
{
    public int StartIndex { get; init; }
    public int Count { get; init; } = 50;
    public string? SessionId { get; init; }
    public PhotoSetDefinition? Definition { get; init; }
}

public record PhotoSetQueryResponse
{
    public string SessionId { get; init; } = "";
    public IReadOnlyList<PhotoMetadata> Photos { get; init; } = Array.Empty<PhotoMetadata>();
    public int TotalCount { get; init; }
    public int StartIndex { get; init; }
    public bool HasMore { get; init; }
}

public record PhotoMetadata
{
    public string Id { get; init; } = "";
    public string FileName { get; init; } = "";
    public DateTime? CapturedAt { get; init; }
    public DateTime CreatedAt { get; init; }
    public int Rating { get; init; }
    public bool IsFavorite { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }

    public static PhotoMetadata From(PhotoAsset p) => new()
    {
        Id = p.Id,
        FileName = p.OriginalFileName,
        CapturedAt = p.CapturedAt,
        CreatedAt = p.CreatedAt.UtcDateTime,
        Rating = p.Rating,
        IsFavorite = p.IsFavorite,
        Width = p.Width,
        Height = p.Height
    };
}

public class PhotoSetSession : Entity
{
    public string Context { get; set; } = "all-photos";
    public string? SearchQuery { get; set; }
    public double? SearchAlpha { get; set; }
    public string? CollectionId { get; set; }
    public string? EventId { get; set; }
    public string SortBy { get; set; } = "capturedAt";
    public string SortOrder { get; set; } = "desc";
    public int TotalCount { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    [Ttl, ExpiresAfter("24h")]
    public DateTimeOffset? ExpiresAt { get; set; }

    public static async Task<PhotoSetSession> Create(PhotoSetDefinition def, CancellationToken ct = default)
    {
        var count = def.Context switch
        {
            "all-photos" => (int)await PhotoAsset.Count.Exact(ct),
            "favorites" => (int)await PhotoAsset.Where(p => p.IsFavorite).Count.Optimized(ct),
            "event" when !string.IsNullOrEmpty(def.EventId) => (int)await PhotoAsset.Where(p => p.EventId == def.EventId).Count.Optimized(ct),
            "collection" when !string.IsNullOrEmpty(def.CollectionId) => (await Collection.Get(def.CollectionId!, ct) ?? throw new KeyNotFoundException($"Collection {def.CollectionId} not found")).PhotoIds is { Count: > 0 } ids
                ? (int)await PhotoAsset.Where(p => ids.Contains(p.Id)).Count.Optimized(ct)
                : 0,
            "search" when !string.IsNullOrEmpty(def.SearchQuery) => (await PhotoWorkloads.HybridSearch(def.SearchQuery!, def.EventId, def.SearchAlpha ?? 0.5, 200, ct)).Count,
            "event" or "collection" or "search" => throw new ArgumentException($"{def.Context} target parameter is required"),
            _ => throw new ArgumentException($"Unknown context: {def.Context}")
        };

        return await new PhotoSetSession
        {
            Context = def.Context,
            SearchQuery = def.SearchQuery,
            SearchAlpha = def.SearchAlpha,
            CollectionId = def.CollectionId,
            EventId = def.EventId,
            SortBy = def.SortBy,
            SortOrder = def.SortOrder,
            TotalCount = count,
            CreatedAt = DateTimeOffset.UtcNow
        }.Save(ct);
    }

    public static Task<List<PhotoAsset>> ExecuteQuery(PhotoSetSession s, int startIndex, int count, CancellationToken ct = default)
        => QueryWindow(s.Context, s.CollectionId, s.EventId, s.SearchQuery, s.SearchAlpha ?? 0.5, s.SortBy, s.SortOrder, startIndex, count, ct);

    public static Task<List<PhotoAsset>> Materialize(PhotoSetDefinition d, CancellationToken ct = default)
        => QueryWindow(d.Context, d.CollectionId, d.EventId, d.SearchQuery, d.SearchAlpha ?? 0.5, d.SortBy, d.SortOrder, 0, int.MaxValue, ct);

    private static async Task<List<PhotoAsset>> QueryWindow(
        string context,
        string? collectionId,
        string? eventId,
        string? searchQuery,
        double searchAlpha,
        string sortBy,
        string sortOrder,
        int skip,
        int take,
        CancellationToken ct)
    {
        if (context == "collection")
        {
            if (string.IsNullOrEmpty(collectionId)) throw new ArgumentException("CollectionId required");
            var ids = (await Collection.Get(collectionId, ct))?.PhotoIds.Skip(skip).Take(take).ToList() ?? [];
            return ids.Count == 0 ? [] : (await PhotoAsset.Get(ids, ct)).OfType<PhotoAsset>().ToList();
        }

        if (context == "search")
        {
            if (string.IsNullOrEmpty(searchQuery)) throw new ArgumentException("SearchQuery required");
            return (await PhotoWorkloads.HybridSearch(searchQuery, eventId, searchAlpha, (int)Math.Min((long)skip + take, 200), ct))
                .Skip(skip)
                .Take(take)
                .ToList();
        }

        var scope = context switch
        {
            "all-photos" => PhotoAsset.Where((Filter?)null),
            "favorites" => PhotoAsset.Where(p => p.IsFavorite),
            "event" when !string.IsNullOrEmpty(eventId) => PhotoAsset.Where(p => p.EventId == eventId),
            "event" => throw new ArgumentException("EventId required"),
            _ => throw new ArgumentException($"Unknown context: {context}")
        };

        var asc = sortOrder == "asc";
        if (sortBy is "createdAt" or "rating" or "fileName")
        {
            scope = sortBy switch
            {
                "createdAt" => asc ? scope.Sort(static b => b.OrderBy(p => p.CreatedAt)) : scope.Sort(static b => b.OrderByDescending(p => p.CreatedAt)),
                "rating" => asc ? scope.Sort(static b => b.OrderBy(p => p.Rating)) : scope.Sort(static b => b.OrderByDescending(p => p.Rating)),
                _ => asc ? scope.Sort(static b => b.OrderBy(p => p.OriginalFileName)) : scope.Sort(static b => b.OrderByDescending(p => p.OriginalFileName)),
            };

            if (take <= 0) return [];
            if (take < int.MaxValue && skip >= 0 && skip % take == 0)
            {
                return (await scope.Page((skip / take) + 1, take, ct)).ToList();
            }

            return (await scope.ToList(ct)).Skip(skip).Take(take).ToList();
        }

        var rows = await scope.ToList(ct);
        return (asc ? rows.OrderBy(p => p.CapturedAt ?? p.CreatedAt) : rows.OrderByDescending(p => p.CapturedAt ?? p.CreatedAt))
            .Skip(skip)
            .Take(take)
            .ToList();
    }
}

public enum GalleryGrantOutcome
{
    Granted,
    PersonNotFound,
    PersonInactive,
    EventNotFound
}

public record GalleryGrantResult(GalleryGrantOutcome Outcome, GalleryGrant? Grant);

[HostScoped]
public class GalleryGrant : Entity
{
    public static class Permission
    {
        public const string View = "view";
        public const string Select = "select";
        public const string Comment = "comment";
    }

    public static class Template
    {
        public const string Viewer = "viewer";
        public const string Proofer = "proofer";
    }

    public const string TenantRole = "guest";

    public string IdentityId { get; set; } = "";
    public string EventId { get; set; } = "";
    public string StudioTenantId { get; set; } = "";
    public List<string> Permissions { get; set; } = [Permission.View];
    public DateTimeOffset? ExpiresAt { get; set; }
    public bool IsActive { get; set; } = true;

    [Timestamp]
    public DateTimeOffset CreatedAt { get; set; }

    public bool Allows(string permission)
        => IsActive
            && Permissions.Contains(permission, StringComparer.OrdinalIgnoreCase)
            && (ExpiresAt is null || DateTimeOffset.UtcNow < ExpiresAt);

    public static string KeyFor(string identityId, string eventId) => DeterministicId.From(identityId, eventId);

    public static async Task<GalleryGrantResult> Grant(
        string studioTenantId,
        string eventId,
        string personId,
        string role = Template.Proofer,
        CancellationToken ct = default)
    {
        var person = await PersonIdentity.Get(personId, ct);
        if (person is null) return new(GalleryGrantOutcome.PersonNotFound, null);
        if (!person.IsActive) return new(GalleryGrantOutcome.PersonInactive, null);

        using (Tenant.Use(studioTenantId))
        {
            if (await Event.Get(eventId, ct) is null)
            {
                return new(GalleryGrantOutcome.EventNotFound, null);
            }
        }

        List<string> perms = string.Equals(role, Template.Viewer, StringComparison.OrdinalIgnoreCase)
            ? [Permission.View]
            : [Permission.View, Permission.Select, Permission.Comment];

        var grant = await new GalleryGrant
        {
            Id = KeyFor(personId, eventId),
            IdentityId = personId,
            EventId = eventId,
            StudioTenantId = studioTenantId,
            Permissions = perms
        }.Save(ct);

        await new Membership
        {
            Id = Membership.KeyFor(studioTenantId, personId),
            TenantId = studioTenantId,
            IdentityId = personId,
            Roles = { TenantRole }
        }.Save(ct);

        return new(GalleryGrantOutcome.Granted, grant);
    }
}

[HostScoped]
public class ProofSelection : Entity
{
    public string GuestIdentityId { get; set; } = "";
    public string EventId { get; set; } = "";
    public string PhotoId { get; set; } = "";
    public string StudioTenantId { get; set; } = "";
    public bool IsFavorite { get; set; }
    public int Rating { get; set; }
    public bool IsSelected { get; set; }
    public string? Comment { get; set; }

    [Timestamp(OnSave = true)]
    public DateTimeOffset UpdatedAt { get; set; }

    public static string KeyFor(string guestIdentityId, string photoId) => DeterministicId.From(guestIdentityId, photoId);

    public static async Task<ProofSelection> Mark(
        string guestId,
        string eventId,
        string photoId,
        string studioTenantId,
        bool? favorite = null,
        int? rating = null,
        bool? selected = null,
        string? comment = null,
        CancellationToken ct = default)
    {
        var key = KeyFor(guestId, photoId);
        var sel = await ProofSelection.Get(key, ct) ?? new ProofSelection { Id = key };
        (sel.GuestIdentityId, sel.EventId, sel.PhotoId, sel.StudioTenantId) = (guestId, eventId, photoId, studioTenantId);
        if (favorite is not null) sel.IsFavorite = favorite.Value;
        if (rating is not null) sel.Rating = rating.Value;
        if (selected is not null) sel.IsSelected = selected.Value;
        if (comment is not null) sel.Comment = comment;
        return await sel.Save(ct);
    }

    public static async Task<IReadOnlyList<ProofSelection>> SelectionsForEvent(string eventId, string studioTenantId, CancellationToken ct = default)
        => await ProofSelection.Where(p => p.EventId == eventId && p.StudioTenantId == studioTenantId && p.IsSelected).ToList(ct);
}

public class ClientAccessClosureReceipt : Entity, IAmbientExempt
{
    public string GuestIdentityId { get; set; } = "";
    public string StudioTenantId { get; set; } = "";
    public int GrantsRemoved { get; set; }
    public int SelectionsRemoved { get; set; }
    public string SeatReceiptId { get; set; } = "";
    public string SeatReceiptHash { get; set; } = "";
    public List<string> Surfaces { get; set; } = new();
    public string HashAlgorithm { get; set; } = "sha256-content";
    public DateTimeOffset OccurredAt { get; set; }
    public string Hash { get; set; } = "";

    public string ComputeHash() => DeterministicId.From(
        "client-access-closure-v1",
        GuestIdentityId,
        StudioTenantId,
        GrantsRemoved.ToString(),
        SelectionsRemoved.ToString(),
        SeatReceiptId,
        SeatReceiptHash,
        string.Join(",", Surfaces),
        HashAlgorithm,
        OccurredAt.ToUnixTimeMilliseconds().ToString());

    public bool HasValidHash() => Hash.Length > 0 && string.Equals(Hash, ComputeHash(), StringComparison.Ordinal);

    public static async Task<ClientAccessClosureReceipt> CloseAccess(
        string guestId,
        string studioTenantId,
        DeprovisioningService platform,
        CancellationToken ct = default)
    {
        var grantsRemoved = (int)await GalleryGrant.Where(g => g.IdentityId == guestId && g.StudioTenantId == studioTenantId).Remove(ct);
        var selectionsRemoved = (int)await ProofSelection.Where(p => p.GuestIdentityId == guestId && p.StudioTenantId == studioTenantId).Remove(ct);

        var seat = await platform.RemoveFromTenantAsync(guestId, studioTenantId, ct);
        var receipt = new ClientAccessClosureReceipt
        {
            GuestIdentityId = guestId,
            StudioTenantId = studioTenantId,
            GrantsRemoved = grantsRemoved,
            SelectionsRemoved = selectionsRemoved,
            SeatReceiptId = seat.Id,
            SeatReceiptHash = seat.Hash,
            Surfaces = { "gallery-grant", "proof-selection", "membership" },
            OccurredAt = DateTimeOffset.UtcNow
        };
        receipt.Hash = receipt.ComputeHash();
        return await receipt.Save(ct);
    }
}
