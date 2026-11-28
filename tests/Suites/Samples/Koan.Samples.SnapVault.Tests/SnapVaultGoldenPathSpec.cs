using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using AwesomeAssertions;
using Koan.Core.Diagnostics;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Vector;
using Koan.Jobs;
using Koan.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using SnapVault.Domain;
using Xunit;

namespace Koan.Samples.SnapVault.Tests;

/// <summary>Proves the public local-first path through SnapVault's real HTTP, Jobs, Data, Storage, and Media surfaces.</summary>
[Collection("snapvault")]
public sealed class SnapVaultGoldenPathSpec(SnapVaultHostFixture fixture)
{
    private const string LocalDevelopmentTenant = "dev";

    [Fact]
    public async Task Fresh_development_host_accepts_and_serves_one_photo_without_external_services()
    {
        using var client = fixture.CreateClient();
        var ct = TestContext.Current.CancellationToken;

        (await client.GetAsync("/health/ready", ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        var fileName = $"meaningful-{Guid.NewGuid():N}.jpg";
        using var upload = new MultipartFormDataContent();
        var file = new ByteArrayContent(await TinyJpegAsync());
        file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        upload.Add(file, "files", fileName);

        var accepted = await client.PostAsync("/api/photos/upload", upload, ct);
        accepted.StatusCode.Should().Be(HttpStatusCode.OK);
        using var acceptance = JsonDocument.Parse(await accepted.Content.ReadAsStringAsync(ct));
        acceptance.RootElement.GetProperty("totalQueued").GetInt64().Should().Be(1);
        acceptance.RootElement.GetProperty("totalFailed").GetInt32().Should().Be(0);
        var batchId = acceptance.RootElement.GetProperty("jobId").GetString()!;

        var orchestrator = fixture.Host.Services.GetRequiredService<JobOrchestrator>();
        for (var attempt = 0; attempt < 5; attempt++)
        {
            await orchestrator.DrainAsync(ct);
            using (Tenant.Use(LocalDevelopmentTenant))
            {
                var work = await PhotoProcessingJob.Where(job => job.BatchJobId == batchId).ToList(ct);
                if (work.Count == 1 && await PhotoProcessingJob.Jobs.Status(work[0].Id, ct) == JobStatus.Completed)
                    break;
            }
        }

        PhotoAsset photo;
        using (Tenant.Use(LocalDevelopmentTenant))
        {
            var matches = await PhotoAsset.Where(candidate => candidate.OriginalFileName == fileName).ToList(ct);
            photo = matches.Should().ContainSingle().Subject;
            photo.Width.Should().Be(8);
            photo.Height.Should().Be(6);
            (await Event.Get(photo.EventId, ct)).Should().NotBeNull();
        }

        var original = await client.GetAsync($"/media/{photo.Id}", ct);
        original.StatusCode.Should().Be(HttpStatusCode.OK);
        original.Content.Headers.ContentType!.MediaType.Should().Be("image/jpeg");
        (await original.Content.ReadAsByteArrayAsync(ct)).Should().NotBeEmpty();

        var gallery = await client.GetAsync($"/media/{photo.Id}/gallery", ct);
        gallery.StatusCode.Should().Be(HttpStatusCode.OK);
        gallery.Content.Headers.ContentType!.MediaType.Should().Be("image/jpeg");

        (await client.GetAsync("/health/ready", ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        var facts = fixture.Host.Services.GetRequiredService<IKoanRuntimeFacts>().Current;
        facts.Complete.Should().BeTrue();
        Vector<PhotoAsset>.IsAvailable.Should().BeTrue();
        facts.Facts.Should().NotContain(fact => fact.State == KoanFactState.CollectionFailed);
        facts.Facts.Should().Contain(fact =>
            fact.Subject == "data:default"
            && fact.Summary.Contains("sqlite", StringComparison.OrdinalIgnoreCase));
        facts.Facts.Should().Contain(fact =>
            fact.Summary.Contains("sqlite-vec", StringComparison.OrdinalIgnoreCase)
            || fact.Subject.Contains("SqliteVec", StringComparison.OrdinalIgnoreCase));
    }

    private static Task<byte[]> TinyJpegAsync()
    {
        using var image = new SKBitmap(8, 6);
        image.Erase(SKColors.Black);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 75);
        return Task.FromResult(data.ToArray());
    }
}
