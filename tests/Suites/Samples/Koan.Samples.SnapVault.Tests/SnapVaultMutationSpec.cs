using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.AI;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;
using Koan.Core.Json;
using Koan.Data.Core;
using Koan.Media.Web.Routing;
using Koan.Tenancy;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SnapVault.Configuration;
using SnapVault.Controllers;
using SnapVault.Models;
using SnapVault.Services;
using SnapVault.Services.AI;
using Xunit;

namespace Koan.Samples.SnapVault.Tests;

/// <summary>
/// Studio mutation surface, structural lifecycle cleanup, and v2 AI/read-controller contracts.
/// </summary>
[Collection("snapvault")]
public sealed class SnapVaultMutationSpec
{
    private readonly SnapVaultHostFixture _fx;
    public SnapVaultMutationSpec(SnapVaultHostFixture fx) => _fx = fx;

    private T Svc<T>() where T : notnull => _fx.Host.Services.GetRequiredService<T>();
    private static string Stamp() => Guid.NewGuid().ToString("n").Substring(0, 8);

    private PhotosController Photos() => new(Svc<PhotoSetService>(), Svc<PhotoProcessingService>());

    [Fact(DisplayName = "delete cleanup: removing a photo evicts its cached renders and prunes it from collections")]
    public async Task Delete_evicts_renders_and_prunes_collections()
    {
        var studio = "studio-" + Stamp();
        using (Tenant.Use(studio))
        {
            var ev = new Event { Name = "Shoot" }; await ev.Save();
            var p0 = new PhotoAsset { EventId = ev.Id, OriginalFileName = "0.jpg" }; await p0.Save();
            var p1 = new PhotoAsset { EventId = ev.Id, OriginalFileName = "1.jpg" }; await p1.Save();
            var p2 = new PhotoAsset { EventId = ev.Id, OriginalFileName = "2.jpg" }; await p2.Save();

            var render = new MediaDerivation
            {
                Id = MediaDerivation.KeyFor(p0.Id, "fingerprint-1"),
                Key = "render-blob-" + Stamp(),
                SourceMediaId = p0.Id,
                DerivationKey = "fingerprint-1",
            };
            await render.Save();

            var col = new Collection { Name = "Picks", PhotoIds = { p2.Id, p0.Id, p1.Id } }; await col.Save();

            await p0.Remove();

            (await MediaDerivation.Query(d => d.SourceMediaId == p0.Id)).Should().BeEmpty();

            var reloaded = await Collection.Get(col.Id, CancellationToken.None);
            reloaded!.PhotoIds.Should().Equal(p2.Id, p1.Id);
        }
    }

    [Fact(DisplayName = "rate: out-of-range is rejected; a valid rating persists")]
    public async Task Rate_validates_and_persists()
    {
        var studio = "studio-" + Stamp();
        using (Tenant.Use(studio))
        {
            var ev = new Event { Name = "Shoot" }; await ev.Save();
            var photo = new PhotoAsset { EventId = ev.Id, OriginalFileName = "r.jpg" }; await photo.Save();
            var ctrl = Photos();

            (await ctrl.Rate(photo.Id, new RateRequest { Rating = 6 })).Should().BeOfType<BadRequestObjectResult>();
            (await ctrl.Rate(photo.Id, new RateRequest { Rating = -1 })).Should().BeOfType<BadRequestObjectResult>();

            (await ctrl.Rate(photo.Id, new RateRequest { Rating = 4 })).Should().BeOfType<OkObjectResult>();
            (await PhotoAsset.Get(photo.Id, CancellationToken.None))!.Rating.Should().Be(4);
        }
    }

    [Fact(DisplayName = "fact lock: the fact key is normalized to lowercase (INV-1) regardless of request casing")]
    public async Task Fact_lock_normalizes_key_to_lowercase()
    {
        var studio = "studio-" + Stamp();
        using (Tenant.Use(studio))
        {
            var ev = new Event { Name = "Shoot" }; await ev.Save();
            var photo = new PhotoAsset
            {
                EventId = ev.Id,
                OriginalFileName = "f.jpg",
                AiAnalysis = new AiAnalysis { Summary = "s", Facts = { ["mood"] = "calm" } },
            };
            await photo.Save();

            (await Photos().ToggleFactLock(photo.Id, "MOOD")).Should().BeOfType<OkObjectResult>();

            var reloaded = await PhotoAsset.Get(photo.Id, CancellationToken.None);
            reloaded!.AiAnalysis!.LockedFactKeys.Should().Contain("mood").And.NotContain("MOOD");
        }
    }

    [Fact(DisplayName = "collection cap: adding beyond MaxPhotosPerCollection is refused with a 'limit' message")]
    public async Task Collection_cap_is_enforced_with_limit_message()
    {
        var studio = "studio-" + Stamp();
        using (Tenant.Use(studio))
        {
            var ev = new Event { Name = "Shoot" }; await ev.Save();
            var p0 = new PhotoAsset { EventId = ev.Id, OriginalFileName = "0.jpg" }; await p0.Save();
            var p1 = new PhotoAsset { EventId = ev.Id, OriginalFileName = "1.jpg" }; await p1.Save();
            var col = new Collection { Name = "Tiny" }; await col.Save();

            var ctrl = new CollectionsController(Options.Create(new CollectionOptions { MaxPhotosPerCollection = 1 }));
            var result = await ctrl.AddPhotos(col.Id, new CollectionPhotosRequest { PhotoIds = { p0.Id, p1.Id } });

            var bad = result.Should().BeOfType<BadRequestObjectResult>().Subject;
            var error = bad.Value!.GetType().GetProperty("error")!.GetValue(bad.Value)!.ToString();
            error.Should().Contain("limit");

            (await Collection.Get(col.Id, CancellationToken.None))!.PhotoIds.Should().BeEmpty();
        }
    }

    [Fact(DisplayName = "seal: EntityReadController does not expose raw write verbs while domain verbs succeed")]
    public async Task Raw_write_verbs_are_sealed()
    {
        var ct = TestContext.Current.CancellationToken;
        PhotoAsset photo;
        using (Tenant.Use("dev"))
        {
            var ev = new Event { Name = "Seal Shoot" }; await ev.Save(ct);
            photo = new PhotoAsset { EventId = ev.Id, OriginalFileName = "seal.jpg" }; await photo.Save(ct);
        }

        using var client = _fx.CreateClient();

        var postRaw = await client.PostAsJsonAsync("/api/photos", new { originalFileName = "rogue.jpg" }, ct);
        postRaw.StatusCode.Should().BeOneOf(HttpStatusCode.MethodNotAllowed, HttpStatusCode.NotFound);

        var deleteRaw = await client.DeleteAsync($"/api/photos/{photo.Id}", ct);
        deleteRaw.StatusCode.Should().BeOneOf(HttpStatusCode.MethodNotAllowed, HttpStatusCode.NotFound);

        using var patchReq = new HttpRequestMessage(HttpMethod.Patch, $"/api/photos/{photo.Id}")
        {
            Content = JsonContent.Create(new { eventId = "other" })
        };
        var patchRaw = await client.SendAsync(patchReq, ct);
        patchRaw.StatusCode.Should().BeOneOf(HttpStatusCode.MethodNotAllowed, HttpStatusCode.NotFound);

        var fav = await client.PostAsync($"/api/photos/{photo.Id}/favorite", null, ct);
        fav.StatusCode.Should().Be(HttpStatusCode.OK);

        var rate = await client.PostAsJsonAsync($"/api/photos/{photo.Id}/rate", new { rating = 5 }, ct);
        rate.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact(DisplayName = "catalog: embedded analysis styles are seeded once and served in priority order")]
    public async Task Analysis_styles_active_returns_seeded_catalog()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = _fx.CreateClient();

        var res = await client.GetAsync("/api/analysis-styles/active", ct);
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        var styles = await res.Content.ReadFromJsonAsync<List<AnalysisStyleDefinition>>(ct);
        styles.Should().NotBeNull();
        styles!.Count.Should().BeGreaterThanOrEqualTo(15);
        styles[0].Id.Should().Be("smart");
        styles.Select(static s => s.Priority).Should().BeInAscendingOrder();
    }

    [Fact(DisplayName = "restyle: unknown photo returns 404; unconfigured image AI returns 503")]
    public async Task Restyle_handles_missing_photo_and_unconfigured_provider()
    {
        var ct = TestContext.Current.CancellationToken;
        PhotoAsset photo;
        using (Tenant.Use("dev"))
        {
            var ev = new Event { Name = "Restyle Shoot" }; await ev.Save(ct);
            photo = new PhotoAsset { EventId = ev.Id, OriginalFileName = "restyle.jpg" }; await photo.Save(ct);
        }

        using var client = _fx.CreateClient();
        (await client.PostAsync($"/api/photos/missing-{Stamp()}/restyle", null, ct))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.PostAsync($"/api/photos/{photo.Id}/restyle", null, ct))
            .StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
    }

    [Fact(DisplayName = "ai understand: PhotoCritique populates tags, mood, objects, and preserves locked holds")]
    public async Task Regenerate_uses_photo_critique_and_preserves_locks()
    {
        var studio = "studio-" + Stamp();
        var critique = new PhotoCritique(
            Description: "Golden-hour mountain ridge overlooking misty pine forest.",
            Tags: ["golden-hour", "mountains", "pine-forest"],
            Mood: "serene",
            DetectedObjects: ["mountain", "pine-tree"],
            DominantColors: ["amber", "forest-green"],
            Facts: [new PhotoFact("type", ["landscape"]), new PhotoFact("Mood", ["serene"])]);

        var pipeline = new StubCritiquePipeline(JsonSerializer.Serialize(critique, KoanJson.WireOptions));
        using (Ai.With(pipeline))
        using (Tenant.Use(studio))
        {
            var ev = new Event { Name = "Vista" }; await ev.Save();
            var photo = new PhotoAsset
            {
                EventId = ev.Id,
                OriginalFileName = "ridge.jpg",
                AiAnalysis = new AiAnalysis
                {
                    Summary = "Locked custom summary",
                    SummaryLocked = true,
                    Facts = { ["mood"] = "locked-mood" },
                    LockedFactKeys = { "mood" },
                },
            };
            await photo.Save();

            var updated = await Svc<PhotoProcessingService>().RegenerateAIAnalysis(photo.Id, "landscape");
            updated.MoodDescription.Should().Be("serene");
            updated.DetectedObjects.Should().Equal("mountain", "pine-tree");
            updated.AutoTags.Should().Contain("golden-hour");
            updated.AiAnalysis!.Summary.Should().Be("Locked custom summary");
            updated.AiAnalysis.Facts["mood"].Should().Be("locked-mood");
            updated.AiAnalysis.Facts["type"].Should().Be("landscape");
        }
    }

    private sealed class StubCritiquePipeline(string json) : IAiPipeline
    {
        public Task<AiChatResponse> Prompt(AiChatRequest request, CancellationToken ct = default)
            => Task.FromResult(new AiChatResponse { Text = json, FinishReason = "stop" });

        public Task<string> Prompt(string message, string? model = null, AiPromptOptions? opts = null, CancellationToken ct = default)
            => Task.FromResult(json);

        public IAsyncEnumerable<AiChatChunk> Stream(AiChatRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public IAsyncEnumerable<AiChatChunk> Stream(string message, string? model = null, AiPromptOptions? opts = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<AiEmbeddingsResponse> Embed(AiEmbeddingsRequest request, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
