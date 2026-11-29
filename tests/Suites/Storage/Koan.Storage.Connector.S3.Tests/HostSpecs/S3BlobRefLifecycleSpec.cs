using System.Net;
using System.Text;
using Koan.Data.Core;
using Koan.Storage.Connector.S3.Tests.Oracle;
using Koan.Storage.Model;
using Koan.Tenancy;

namespace Koan.Storage.Connector.S3.Tests.HostSpecs;

/// <summary>
/// STOR-0012 on S3, through a real <c>AddKoan()</c> host: a <see cref="BlobRef"/> stores, reads, stats and presigns
/// through the S3 provider under the tenant's physical prefix, and an owned reference that is replaced or whose
/// owner is removed is deleted from S3 after commit — and only after commit. Every check of "deleted" or "kept" is
/// made against what the oracle actually holds, never against the provider's own answer.
/// </summary>
[Collection(S3HostCollection.Name)]
public sealed class S3BlobRefLifecycleSpec(S3HostFixture fixture)
{
    private const string TenantId = "acme";

    private static byte[] Bytes(string value) => Encoding.UTF8.GetBytes(value);

    private static string PhysicalKey(BlobRef blob) => $"{TenantId}/{blob.Key}";

    [Fact]
    public async Task A_BlobRef_stores_reads_stats_and_presigns_through_S3_under_the_tenant_prefix()
    {
        using var scope = Tenant.Use(TenantId);
        var payload = Bytes("%PDF-1.7 quarterly report");

        var blob = await BlobRef.Store(payload, "quarterly report.pdf");

        blob.Provider.Should().Be("s3");
        blob.Container.Should().Be(S3HostFixture.Container);
        blob.Key.Should().MatchRegex("^[0-9a-f]{32}/quarterly report\\.pdf$");
        blob.ContentType.Should().Be("application/pdf");
        fixture.Physical(PhysicalKey(blob)).Should().Equal(payload);

        (await blob.ReadAllBytes()).Should().Equal(payload);
        var stat = await blob.Head();
        stat.Should().NotBeNull();
        stat!.Length.Should().Be(payload.Length);
        stat.ContentType.Should().Be(blob.ContentType);

        var url = await fixture.Storage.TryPresignRead("", blob.Container!, blob.Key, TimeSpan.FromMinutes(5));
        url.Should().NotBeNull("S3 declares PresignedRead and signs locally, so TryPresignRead must not fall back to null");
        Uri.UnescapeDataString(url!.AbsolutePath).Should().Be($"/{fixture.Bucket}/{PhysicalKey(blob)}");
        using var http = new HttpClient();
        using var response = await http.GetAsync(url);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsByteArrayAsync()).Should().Equal(payload);
    }

    [Fact]
    public async Task Replacing_an_owned_BlobRef_deletes_the_orphan_from_S3_after_save()
    {
        using var scope = Tenant.Use(TenantId);
        var first = await BlobRef.Store(Bytes("v1"), "contract.txt");
        var second = await BlobRef.Store(Bytes("v2"), "contract.txt");
        var dossier = new S3Dossier { Title = "replace", Document = first };
        await dossier.Save();

        dossier.Document = second;
        await dossier.Save();

        fixture.Physical(PhysicalKey(first)).Should().BeNull("the replaced reference is an orphan and is collected");
        fixture.Physical(PhysicalKey(second)).Should().Equal(Bytes("v2"));
        fixture.Wire.JournalOf(S3Operation.DeleteObject)
            .Should().ContainSingle(entry => entry.Key == PhysicalKey(first) && entry.Verified && entry.Status == 204);
    }

    [Fact]
    public async Task A_rolled_back_replacement_keeps_the_blob_and_a_committed_one_collects_it()
    {
        using var scope = Tenant.Use(TenantId);
        var first = await BlobRef.Store(Bytes("keep me"), "evidence.txt");
        var second = await BlobRef.Store(Bytes("replacement"), "evidence.txt");
        var dossier = new S3Dossier { Title = "rollback", Document = first };
        await dossier.Save();

        using (EntityContext.Transaction("s3-gc-rollback"))
        {
            dossier.Document = second;
            await dossier.Save();
            await EntityContext.Rollback();
        }

        fixture.Physical(PhysicalKey(first)).Should().NotBeNull("a rolled-back replacement must not delete the prior blob");

        var reloaded = await S3Dossier.Get(dossier.Id);
        reloaded!.Document!.Key.Should().Be(first.Key);
        using (EntityContext.Transaction("s3-gc-commit"))
        {
            reloaded.Document = second;
            await reloaded.Save();
            fixture.Physical(PhysicalKey(first)).Should().NotBeNull("collection waits for the commit");
            await EntityContext.Commit();
        }

        fixture.Physical(PhysicalKey(first)).Should().BeNull();
        fixture.Physical(PhysicalKey(second)).Should().NotBeNull();
    }

    [Fact]
    public async Task Removing_the_owner_deletes_its_blob_from_S3()
    {
        using var scope = Tenant.Use(TenantId);
        var blob = await BlobRef.Store(Bytes("owned"), "owned.txt");
        var dossier = new S3Dossier { Title = "remove", Document = blob };
        await dossier.Save();
        fixture.Physical(PhysicalKey(blob)).Should().NotBeNull();

        await dossier.Remove();

        fixture.Physical(PhysicalKey(blob)).Should().BeNull();
    }
}
