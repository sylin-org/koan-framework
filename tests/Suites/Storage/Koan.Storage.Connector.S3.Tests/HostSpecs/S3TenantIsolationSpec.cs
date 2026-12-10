using System.Net;
using System.Text;
using Koan.Core.Failures;
using Koan.Core.Scope;
using Koan.Data.Core;
using Koan.Storage.Abstractions;
using Koan.Storage.Connector.S3.Infrastructure;
using Koan.Storage.Connector.S3.Tests.Conformance;
using Koan.Storage.Connector.S3.Tests.Oracle;
using Koan.Tenancy;
using Koan.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Koan.Storage.Connector.S3.Tests.HostSpecs;

/// <summary>
/// STOR-0011 on Amazon S3's wire: the storage analogue of <c>DataAxis.AssertNoLeak</c>, through a real
/// <c>AddKoan()</c> host whose profile elects the S3 provider. Two tenants writing the same logical key land on two
/// physical keys (asserted against what the oracle actually stores), and each storage verb gets its own leg proving
/// one tenant cannot read, range, stat, presign, list, or delete the other's object.
/// </summary>
[Collection(S3HostCollection.Name)]
public sealed class S3TenantIsolationSpec(S3HostFixture fixture)
{
    private const string Acme = "acme";
    private const string Globex = "globex";
    private const string Profile = "";
    private const string Container = S3HostFixture.Container;

    private IStorageService Storage => fixture.Storage;

    private static string Stamp() => Guid.NewGuid().ToString("N")[..8];

    private static MemoryStream Text(string value) => new(Encoding.UTF8.GetBytes(value));

    private async Task<string> AcmeOnly()
    {
        var key = $"secret-{Stamp()}/plan.txt";
        using (Tenant.Use(Acme)) await Storage.Put(Profile, Container, key, Text("ACME-PLAN"), "text/plain");
        fixture.Physical($"{Acme}/{key}").Should().NotBeNull();
        return key;
    }

    [Fact]
    public async Task The_same_logical_key_lands_on_one_physical_key_per_tenant()
    {
        var key = $"iso-{Stamp()}/photo.jpg";

        using (Tenant.Use(Acme)) await Storage.Put(Profile, Container, key, Text("ACME-PIXELS"), "image/jpeg");
        using (Tenant.Use(Globex)) await Storage.Put(Profile, Container, key, Text("GLOBEX-PIXELS"), "image/jpeg");

        Encoding.UTF8.GetString(fixture.Physical($"{Acme}/{key}")!).Should().Be("ACME-PIXELS");
        Encoding.UTF8.GetString(fixture.Physical($"{Globex}/{key}")!).Should().Be("GLOBEX-PIXELS");
        fixture.Physical(key).Should().BeNull("no tenant's object is ever stored under the bare logical key");

        using (Tenant.Use(Acme))
        {
            Encoding.UTF8.GetString(await S3ProviderTestIo.ReadAll(await Storage.Read(Profile, Container, key))).Should().Be("ACME-PIXELS");
            var (range, length) = await Storage.ReadRange(Profile, Container, key, 0, 3);
            length.Should().Be(4);
            Encoding.UTF8.GetString(await S3ProviderTestIo.ReadAll(range)).Should().Be("ACME");
        }

        using (Tenant.Use(Globex))
        {
            Encoding.UTF8.GetString(await S3ProviderTestIo.ReadAll(await Storage.Read(Profile, Container, key))).Should().Be("GLOBEX-PIXELS");
        }
    }

    [Fact]
    public async Task A_tenant_cannot_read_range_or_stat_another_tenants_object()
    {
        var key = await AcmeOnly();

        using (Tenant.Use(Globex))
        {
            await ((Func<Task>)(() => Storage.Read(Profile, Container, key))).Should().ThrowAsync<AdapterFailureException>();
            await ((Func<Task>)(() => Storage.ReadRange(Profile, Container, key, 0, 1))).Should().ThrowAsync<AdapterFailureException>();
            (await Storage.Exists(Profile, Container, key)).Should().BeFalse();
            (await Storage.Head(Profile, Container, key)).Should().BeNull();
        }

        using (Tenant.Use(Acme))
        {
            (await Storage.Exists(Profile, Container, key)).Should().BeTrue();
            (await Storage.Head(Profile, Container, key))!.Length.Should().Be("ACME-PLAN".Length);
        }
    }

    [Fact]
    public async Task A_tenant_cannot_presign_its_way_to_another_tenants_object()
    {
        var key = await AcmeOnly();
        using var http = new HttpClient();

        Uri? foreign;
        using (Tenant.Use(Globex)) foreign = await Storage.TryPresignRead(Profile, Container, key, TimeSpan.FromMinutes(5));
        foreign.Should().NotBeNull();
        Uri.UnescapeDataString(foreign!.AbsolutePath).Should().Be($"/{fixture.Bucket}/{Globex}/{key}");
        using (var refused = await http.GetAsync(foreign))
        {
            refused.StatusCode.Should().Be(HttpStatusCode.NotFound, "the URL names globex's physical key, where nothing exists");
        }

        Uri? own;
        using (Tenant.Use(Acme)) own = await Storage.TryPresignRead(Profile, Container, key, TimeSpan.FromMinutes(5));
        using var allowed = await http.GetAsync(own);
        allowed.StatusCode.Should().Be(HttpStatusCode.OK);
        (await allowed.Content.ReadAsStringAsync()).Should().Be("ACME-PLAN");
    }

    [Fact]
    public async Task A_tenant_cannot_delete_another_tenants_object()
    {
        var key = await AcmeOnly();

        using (Tenant.Use(Globex)) (await Storage.Delete(Profile, Container, key)).Should().BeFalse();

        fixture.Physical($"{Acme}/{key}").Should().NotBeNull();
        fixture.Wire.JournalOf(S3Operation.DeleteObject).Should().NotContain(entry => entry.Key == $"{Acme}/{key}");
        using (Tenant.Use(Acme)) (await Storage.Delete(Profile, Container, key)).Should().BeTrue();
        fixture.Physical($"{Acme}/{key}").Should().BeNull();
    }

    [Fact]
    public async Task Listing_is_tenant_bounded_and_projects_logical_keys_across_pages()
    {
        // A container of its own, so the first listing is the one the store answers: the catalogue answers a container
        // only once its rebuild has completed, and the rebuild starts at that first listing.
        var container = $"pages-{Stamp()}";
        var prefix = $"list-{Stamp()}/";
        using (Tenant.Use(Acme))
        {
            foreach (var name in new[] { "a.txt", "b.txt", "c.txt" })
                await Storage.Put(Profile, container, prefix + name, Text("A-" + name), "text/plain");
        }

        using (Tenant.Use(Globex))
        {
            foreach (var name in new[] { "a.txt", "globex-only.txt" })
                await Storage.Put(Profile, container, prefix + name, Text("G-" + name), "text/plain");
        }

        fixture.Wire.ClearJournal();
        using (Tenant.Use(Acme))
            (await Keys(prefix, container)).Should().BeEquivalentTo([prefix + "a.txt", prefix + "b.txt", prefix + "c.txt"]);

        // The store answered that listing: three objects at two per page is two pages, under acme's bound physical prefix.
        var acmePages = fixture.Wire.JournalOf(S3Operation.ListObjectsV2)
            .Where(entry => S3SigV4.ParseQuery(entry.RawQuery).Any(parameter => parameter.Key == "prefix" && parameter.Value == $"{Acme}/{prefix}"))
            .ToList();
        acmePages.Should().HaveCount(2, "three objects at two per page is two pages, and the bound physical prefix is acme's");
        acmePages.Should().OnlyContain(entry => entry.Verified);
        acmePages.Count(entry => entry.HasQueryParameter("continuation-token")).Should().Be(1);

        // Whoever answers from here (store or catalogue) stays tenant-bounded and projects logical keys.
        await Current(container);
        using (Tenant.Use(Acme))
            (await Keys(prefix, container)).Should().BeEquivalentTo([prefix + "a.txt", prefix + "b.txt", prefix + "c.txt"]);
        using (Tenant.Use(Globex))
            (await Keys(prefix, container)).Should().BeEquivalentTo([prefix + "a.txt", prefix + "globex-only.txt"]);
        using (Tenant.Use(Acme))
            (await Keys(null, container)).Should().NotContain(prefix + "globex-only.txt").And.NotContain(key => key.StartsWith(Globex + "/", StringComparison.Ordinal));
    }

    // Until the container's rebuild has completed. The rebuild is not on a clock; the helper bounds the wait.
    private async Task Current(string container)
    {
        var store = fixture.Host.Services.GetServices<IBlobStore>().First(candidate => candidate.Name == S3StorageConstants.ProviderName);
        var id = Catalogue.StoredContainer.IdOf(store.Node.Id, store.Names.Container(container).Value);
        using var scope = fixture.Host.Enter();
        await new FakeTimeProvider().AdvanceUntil(
            async () => (await Catalogue.StoredContainer.Get(id, TestContext.Current.CancellationToken))?.State == Catalogue.StoredContainerState.Current,
            TimeSpan.FromMilliseconds(100),
            TimeSpan.FromMinutes(10),
            TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Tenants_differing_only_in_case_land_on_two_lower_case_prefixes_and_each_lists_its_own()
    {
        var prefix = $"case-{Stamp()}/";
        using (Tenant.Use("Acme"))
        {
            await Storage.Put(Profile, Container, prefix + "plan.txt", Text("UPPER-ACME"), "text/plain");
            await Storage.Put(Profile, Container, prefix + "upper-only.txt", Text("UPPER-ONLY"), "text/plain");
        }

        using (Tenant.Use(Acme))
        {
            (await Storage.Exists(Profile, Container, prefix + "plan.txt")).Should().BeFalse("'Acme' wrote it, and 'acme' is another tenant");
            (await Keys(prefix)).Should().BeEmpty();
            await Storage.Put(Profile, Container, prefix + "plan.txt", Text("LOWER-ACME"), "text/plain");
        }

        Encoding.UTF8.GetString(fixture.Physical($"!acme/{prefix}plan.txt")!).Should().Be("UPPER-ACME", "the particle of 'Acme' is its injective lower-case form");
        Encoding.UTF8.GetString(fixture.Physical($"{Acme}/{prefix}plan.txt")!).Should().Be("LOWER-ACME");

        using (Tenant.Use("Acme"))
        {
            (await Keys(prefix)).Should().BeEquivalentTo([prefix + "plan.txt", prefix + "upper-only.txt"]);
            Encoding.UTF8.GetString(await S3ProviderTestIo.ReadAll(await Storage.Read(Profile, Container, prefix + "plan.txt"))).Should().Be("UPPER-ACME");
        }

        using (Tenant.Use(Acme))
            (await Keys(prefix)).Should().BeEquivalentTo([prefix + "plan.txt"]);
    }

    [Fact]
    public async Task An_unscoped_raw_operation_fails_closed_before_any_request_reaches_S3()
    {
        var before = fixture.Wire.Journal.Count;

        var act = () => Storage.Put(Profile, Container, $"unscoped-{Stamp()}.txt", Text("x"), "text/plain");

        await act.Should().ThrowAsync<ScopeRequiredException>();
        fixture.Wire.Journal.Count.Should().Be(before);
    }

    private async Task<List<string>> Keys(string? prefix, string container = Container)
    {
        var keys = new List<string>();
        await foreach (var item in Storage.ListObjects(Profile, container, prefix)) keys.Add(item.Key);
        return keys;
    }
}
