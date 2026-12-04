using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Pipeline;
using Koan.Data.Core.Routing;
using Koan.Data.Core.Scope;
using Koan.Data.Core.Stores;
using Koan.Web.Authorization;
using Koan.Web.Controllers;
using Koan.Web.Extensions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Koan.Web.Extensions.Tests;

/// <summary>
/// DATA-0183 (03b section Q, 04 section 4, 07): HTTP outward projection of a read-only Entity — 405 with
/// <c>Allow: GET, HEAD</c> and <see cref="StoragePolicyCodes.ReadOnlyRefused"/> after authorization (<c>401</c> first),
/// <c>Koan-Access</c> and access manifest omitting <c>write</c>/<c>remove</c>, <c>/_koan/client.mjs</c> and
/// <c>/_koan/client.d.ts</c> omitting write/transition helpers, Entity-family variant inheritance, and zero route
/// activation when generating <c>client.mjs</c>.
/// </summary>
[Collection(RestEntityCollection.Name)]
public sealed class ReadOnlyHttpSpec(RestEntityWebFactory fx)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task<ReadOnlyCatalogItem> SeedCatalogItem(string id, string name)
    {
        var binding = fx.Services.GetRequiredService<SourceBindings>().For(typeof(ReadOnlyCatalogItem));
        var operation = DataOperationContext.Capture(DataScopeBinding.Empty, "seed read-only catalog", binding.Variants, null, Ct);
        return binding.Path<ReadOnlyCatalogItem, string>().Upsert(
            operation, StoreCall.None, new ReadOnlyCatalogItem { Id = id, Name = name }, Ct);
    }

    [Fact]
    public async Task Write_bulk_and_transition_routes_return_405_with_allow_header_while_reads_succeed()
    {
        await SeedCatalogItem("ro-1", "Seeded");

        var getAll = await fx.Client.GetAsync("/api/ro-catalog", Ct);
        getAll.StatusCode.Should().Be(HttpStatusCode.OK);
        AccessHeader(getAll).Should().Be("read");

        var getOne = await fx.Client.GetAsync("/api/ro-catalog/ro-1", Ct);
        getOne.StatusCode.Should().Be(HttpStatusCode.OK);
        AccessHeader(getOne).Should().Be("read");

        var query = await fx.Client.PostAsJsonAsync("/api/ro-catalog/query", new { }, Ct);
        query.StatusCode.Should().Be(HttpStatusCode.OK);
        AccessHeader(query).Should().Be("read");

        var requests = new (HttpMethod Method, string Path, string? Json)[]
        {
            (HttpMethod.Post, "/api/ro-catalog", """{"id":"ro-2","name":"Blocked"}"""),
            (HttpMethod.Put, "/api/ro-catalog/ro-1", """{"id":"ro-1","name":"Changed"}"""),
            (HttpMethod.Patch, "/api/ro-catalog/ro-1", """{"name":"Patched"}"""),
            (HttpMethod.Delete, "/api/ro-catalog/ro-1", null),
            (HttpMethod.Post, "/api/ro-catalog/bulk", """[{"id":"ro-3","name":"Bulk"}]"""),
            (HttpMethod.Delete, "/api/ro-catalog/bulk", """["ro-1"]"""),
            (HttpMethod.Delete, "/api/ro-catalog?q=Seeded", null),
            (HttpMethod.Delete, "/api/ro-catalog/all", null),
            (HttpMethod.Post, "/api/ro-catalog/ro-1/publish", "{}")
        };

        foreach (var (method, path, json) in requests)
        {
            using var req = new HttpRequestMessage(method, path);
            if (json is not null)
            {
                req.Content = new StringContent(json, Encoding.UTF8, "application/json");
            }

            using var res = await fx.Client.SendAsync(req, Ct);
            res.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed, $"{method} {path} must refuse with 405");
            res.Content.Headers.Allow.Should().Equal("GET", "HEAD");

            var problem = JsonNode.Parse(await res.Content.ReadAsStringAsync(Ct))!.AsObject();
            problem["word"]?.GetValue<string>().Should().Be(StoragePolicyCodes.ReadOnlyRefused);
            problem["detail"]?.GetValue<string>().Should().Contain(nameof(ReadOnlyCatalogItem));
        }

        // Seeded row survived every refused write untouched.
        var after = await fx.Client.GetFromJsonAsync<JsonNode>("/api/ro-catalog/ro-1", Ct);
        after!["name"]!.GetValue<string>().Should().Be("Seeded");
    }

    [Fact]
    public async Task Unauthenticated_write_receives_401_before_read_only_405()
    {
        using var anonPost = new HttpRequestMessage(HttpMethod.Post, "/api/ro-gated")
        {
            Content = new StringContent("""{"id":"g-1","name":"Blocked"}""", Encoding.UTF8, "application/json")
        };
        var anonRes = await fx.Client.SendAsync(anonPost, Ct);
        anonRes.StatusCode.Should().Be(HttpStatusCode.Unauthorized,
            "authorization filters run before the ReadOnlyStorageFilter resource filter");

        using var anonTransition = new HttpRequestMessage(HttpMethod.Post, "/api/ro-gated/g-1/publish")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json")
        };
        var anonTransitionRes = await fx.Client.SendAsync(anonTransition, Ct);
        anonTransitionRes.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        using var authedPost = new HttpRequestMessage(HttpMethod.Post, "/api/ro-gated")
        {
            Content = new StringContent("""{"id":"g-1","name":"Blocked"}""", Encoding.UTF8, "application/json")
        };
        authedPost.Headers.Add("X-Test-User", "alice");
        var authedRes = await fx.Client.SendAsync(authedPost, Ct);
        authedRes.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
        authedRes.Content.Headers.Allow.Should().Equal("GET", "HEAD");

        using var authedTransition = new HttpRequestMessage(HttpMethod.Post, "/api/ro-gated/g-1/publish")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json")
        };
        authedTransition.Headers.Add("X-Test-User", "alice");
        var authedTransitionRes = await fx.Client.SendAsync(authedTransition, Ct);
        authedTransitionRes.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
    }

    [Fact]
    public async Task Access_manifest_and_client_surface_omit_writes_for_read_only_entities_and_keep_them_for_writable()
    {
        await SeedCatalogItem("ro-manifest", "Visible");

        var manifestResp = await fx.Client.GetAsync("/api/ro-catalog?access=true", Ct);
        manifestResp.StatusCode.Should().Be(HttpStatusCode.OK);
        AccessHeader(manifestResp).Should().Be("read");

        var manifestDoc = JsonNode.Parse(await manifestResp.Content.ReadAsStringAsync(Ct))!.AsObject();
        var can = manifestDoc["access"]!["ro-manifest"]!["can"]!.AsArray()
            .Select(static node => node!.GetValue<string>())
            .ToArray();
        can.Should().Equal("read");

        var script = await fx.Client.GetStringAsync("/_koan/client.mjs", Ct);
        var dts = await fx.Client.GetStringAsync("/_koan/client.d.ts", Ct);

        var roScriptLine = script.Split('\n').Single(static line => line.Contains("roCatalog: createEntityClient(", StringComparison.Ordinal));
        roScriptLine.Should().Contain("canList: true");
        roScriptLine.Should().Contain("canGet: true");
        roScriptLine.Should().Contain("canQuery: true");
        roScriptLine.Should().Contain("canWrite: false");
        roScriptLine.Should().Contain("canPatch: false");
        roScriptLine.Should().Contain("canDelete: false");
        roScriptLine.Should().Contain("verbs: []");

        var rwScriptLine = script.Split('\n').Single(static line => line.Contains("rwCatalog: createEntityClient(", StringComparison.Ordinal));
        rwScriptLine.Should().Contain("canWrite: true");
        rwScriptLine.Should().Contain("canPatch: true");
        rwScriptLine.Should().Contain("canDelete: true");
        rwScriptLine.Should().Contain("\"publish\"");

        var roDtsBlock = ExtractClientBlock(dts, "roCatalog");
        roDtsBlock.Should().Contain("list(");
        roDtsBlock.Should().Contain("get(");
        roDtsBlock.Should().Contain("where(");
        roDtsBlock.Should().NotContain("create(");
        roDtsBlock.Should().NotContain("update(");
        roDtsBlock.Should().NotContain("save(");
        roDtsBlock.Should().NotContain("patch(");
        roDtsBlock.Should().NotContain("remove(");
        roDtsBlock.Should().NotContain("transition(");
        roDtsBlock.Should().NotContain("transitions:");

        var rwDtsBlock = ExtractClientBlock(dts, "rwCatalog");
        rwDtsBlock.Should().Contain("create(");
        rwDtsBlock.Should().Contain("update(");
        rwDtsBlock.Should().Contain("save(");
        rwDtsBlock.Should().Contain("patch(");
        rwDtsBlock.Should().Contain("remove(");
        rwDtsBlock.Should().Contain("transition(");
        rwDtsBlock.Should().Contain("transitions:");
    }

    [Fact]
    public async Task Variant_of_read_only_root_refuses_writes_with_405_and_omits_them_from_client_surface()
    {
        var post = await fx.Client.PostAsJsonAsync("/api/ro-family-variant", new { id = "v-1", title = "Root", detail = "Leaf" }, Ct);
        post.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
        post.Content.Headers.Allow.Should().Equal("GET", "HEAD");
        var problem = JsonNode.Parse(await post.Content.ReadAsStringAsync(Ct))!.AsObject();
        problem["word"]?.GetValue<string>().Should().Be(StoragePolicyCodes.ReadOnlyRefused);

        var script = await fx.Client.GetStringAsync("/_koan/client.mjs", Ct);
        var variantLine = script.Split('\n').Single(static line => line.Contains("roFamilyVariant: createEntityClient(", StringComparison.Ordinal));
        variantLine.Should().Contain("canWrite: false");
        variantLine.Should().Contain("canPatch: false");
        variantLine.Should().Contain("canDelete: false");

        var dts = await fx.Client.GetStringAsync("/_koan/client.d.ts", Ct);
        var variantDts = ExtractClientBlock(dts, "roFamilyVariant");
        variantDts.Should().NotContain("create(");
        variantDts.Should().NotContain("save(");
    }

    [Fact]
    public async Task Fetching_client_mjs_does_not_activate_routes_or_add_diagnostics_for_unused_entities()
    {
        var previous = AppHost.Current;
        try
        {
            using var host = Host.CreateDefaultBuilder()
                .ConfigureWebHost(web =>
                {
                    web.UseTestServer();
                    web.UseContentRoot(AppContext.BaseDirectory);
                    web.UseEnvironment("Development");
                    web.ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Koan:Environment"] = "Development",
                        ["Koan:Data:Sources:Default:Adapter"] = "inmemory",
                        ["Koan:Data:Sources:Default:ConnectionString"] = "memory://readonly-activation-test",
                        ["Koan:BackgroundServices:Enabled"] = "false",
                        ["Logging:LogLevel:Default"] = "Warning",
                    }));
                    web.ConfigureServices(services =>
                    {
                        services.AddKoan();
                        services.AddKoanControllersFrom<CogController>();
                    });
                    web.Configure(_ => { });
                })
                .Build();

            await host.StartAsync(Ct);
            using var client = host.GetTestClient();
            client.BaseAddress = new Uri("http://localhost");

            var diagnostics = host.Services.GetRequiredService<IDataDiagnostics>();
            var unusedName = typeof(UnusedCatalogRecord).FullName!;
            var beforeConfigs = diagnostics.GetEntityConfigsSnapshot();
            var beforeParticipations = diagnostics.GetAdapterParticipationsSnapshot();
            var beforePlans = diagnostics.GetSourcePlansSnapshot();

            beforeConfigs.Should().NotContain(c => c.EntityType == unusedName);

            var scriptResp = await client.GetAsync("/_koan/client.mjs", Ct);
            scriptResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var script = await scriptResp.Content.ReadAsStringAsync(Ct);
            script.Should().Contain("roUnused: createEntityClient(");

            diagnostics.GetEntityConfigsSnapshot().Should().NotContain(c => c.EntityType == unusedName);
            diagnostics.GetEntityConfigsSnapshot().Should().BeEquivalentTo(beforeConfigs);
            diagnostics.GetAdapterParticipationsSnapshot().Should().BeEquivalentTo(beforeParticipations);
            diagnostics.GetSourcePlansSnapshot().Should().BeEquivalentTo(beforePlans);

            using (AppHost.PushScope(host.Services))
            {
                (await UnusedCatalogRecord.Get("absent", Ct)).Should().BeNull();
            }

            diagnostics.GetEntityConfigsSnapshot().Should().Contain(c => c.EntityType == unusedName);

            await host.StopAsync(Ct);
        }
        finally
        {
            AppHost.Current = previous;
        }
    }

    private static string AccessHeader(HttpResponseMessage response)
        => response.Headers.TryGetValues("Koan-Access", out var values) ? string.Join(", ", values) : "";

    private static string ExtractClientBlock(string dts, string collectionName)
    {
        var marker = $"  {collectionName}: {{";
        var start = dts.IndexOf(marker, StringComparison.Ordinal);
        start.Should().BeGreaterThanOrEqualTo(0, $"client.d.ts should contain '{collectionName}'");
        var end = dts.IndexOf("\n  };", start, StringComparison.Ordinal);
        end.Should().BeGreaterThan(start);
        return dts[start..end];
    }
}

public enum CatalogStatus
{
    Draft,
    Published
}

[Storage(Name = "ro_catalog_items", ReadOnly = true)]
public sealed class ReadOnlyCatalogItem : Entity, IConfiguredEntity
{
    public string Name { get; set; } = "";
    public CatalogStatus Status { get; set; } = CatalogStatus.Draft;

    public static void Configure() => ReadOnlyCatalogItem.Lifecycle.States(c => c.Status, sm => sm
        .Initial(CatalogStatus.Draft)
        .On("publish", from: CatalogStatus.Draft, to: CatalogStatus.Published));
}

[Route("api/ro-catalog")]
public sealed class ReadOnlyCatalogController : EntityController<ReadOnlyCatalogItem>;

[Storage(Name = "ro_gated_items", ReadOnly = true)]
[Access(all: Access.Authenticated)]
public sealed class GatedReadOnlyItem : Entity, IConfiguredEntity
{
    public string Name { get; set; } = "";
    public CatalogStatus Status { get; set; } = CatalogStatus.Draft;

    public static void Configure() => GatedReadOnlyItem.Lifecycle.States(c => c.Status, sm => sm
        .Initial(CatalogStatus.Draft)
        .On("publish", from: CatalogStatus.Draft, to: CatalogStatus.Published));
}

[Route("api/ro-gated")]
public sealed class GatedReadOnlyController : EntityController<GatedReadOnlyItem>;

[Storage(Name = "rw_catalog_items")]
public sealed class WritableCatalogItem : Entity, IConfiguredEntity
{
    public string Name { get; set; } = "";
    public CatalogStatus Status { get; set; } = CatalogStatus.Draft;

    public static void Configure() => WritableCatalogItem.Lifecycle.States(c => c.Status, sm => sm
        .Initial(CatalogStatus.Draft)
        .On("publish", from: CatalogStatus.Draft, to: CatalogStatus.Published));
}

[Route("api/rw-catalog")]
public sealed class WritableCatalogController : EntityController<WritableCatalogItem>;

[Storage(Name = "ro_family_roots", ReadOnly = true)]
public class ReadOnlyFamilyRoot : Entity
{
    public string Title { get; set; } = "";
}

public sealed class ReadOnlyFamilyVariant : ReadOnlyFamilyRoot
{
    public string Detail { get; set; } = "";
}

[Route("api/ro-family-variant")]
public sealed class ReadOnlyFamilyVariantController : EntityController<ReadOnlyFamilyVariant>;

[Storage(Name = "ro_unused_catalog", ReadOnly = true)]
public sealed class UnusedCatalogRecord : Entity
{
    public string Name { get; set; } = "";
}

[Route("api/ro-unused")]
public sealed class UnusedCatalogController : EntityController<UnusedCatalogRecord>;
