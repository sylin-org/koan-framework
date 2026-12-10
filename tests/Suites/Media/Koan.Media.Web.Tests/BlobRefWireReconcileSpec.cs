using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Storage;
using Koan.Storage.Abstractions;
using Koan.Storage.Model;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Media.Web.Tests;

// SEC-0044: a BlobRef's Key, Provider and Container name the stored object that clean-up removes, so a request body can
// only send back the values it read. Uses the WireOwnedDocument entity and route of BlobRefWireOwnershipSpec.
public sealed class BlobRefWireReconcileSpec
{
    private const string Route = "/api/wire-owned-docs";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A create has no stored reference to send back, so a body naming a blob key is refused and stores no row.
    [Fact]
    public async Task Create_that_names_a_blob_key_is_refused_and_stores_nothing()
    {
        await using var fixture = await Fixture.Start();
        var stored = await BlobRef.Store(Encoding.UTF8.GetBytes("someone-elses"), "other.bin", ct: Ct);
        var id = $"blob-create-{Guid.NewGuid():N}";

        using var created = await fixture.Client.PostAsJsonAsync(Route,
            new { id, file = new { key = stored.Key, container = stored.Container, name = "other.bin" } }, Ct);

        created.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await created.Content.ReadAsStringAsync(Ct)).Should().Contain("key");
        (await WireOwnedDocument.Get(id, Ct)).Should().BeNull();
    }

    // A replacement that sends back the reference it read is accepted, and the stored object stays referenced.
    [Fact]
    public async Task Put_that_sends_back_the_reference_it_read_is_accepted()
    {
        await using var fixture = await Fixture.Start();
        var doc = await new WireOwnedDocument
        {
            File = await BlobRef.Store(Encoding.UTF8.GetBytes("mine"), "mine.bin", ct: Ct)
        }.Save(Ct);

        var body = JsonNode.Parse(await fixture.Client.GetStringAsync($"{Route}/{doc.Id}", Ct))!.AsObject();
        body["file"]!["name"] = "renamed.bin";
        using var put = await fixture.Client.PutAsync($"{Route}/{doc.Id}", JsonContent.Create(body), Ct);

        put.StatusCode.Should().Be(HttpStatusCode.OK, await put.Content.ReadAsStringAsync(Ct));
        var after = (await WireOwnedDocument.Get(doc.Id, Ct))!;
        after.File!.Key.Should().Be(doc.File!.Key);
        after.File.Name.Should().Be("renamed.bin");
        (await fixture.Storage.Exists("", doc.File.Container!, doc.File.Key, Ct)).Should().BeTrue();
    }

    // A replacement that points the reference at another stored object is refused; the stored reference stays.
    [Fact]
    public async Task Put_that_repoints_the_reference_is_refused()
    {
        await using var fixture = await Fixture.Start();
        var doc = await new WireOwnedDocument
        {
            File = await BlobRef.Store(Encoding.UTF8.GetBytes("mine"), "mine.bin", ct: Ct)
        }.Save(Ct);
        var other = await BlobRef.Store(Encoding.UTF8.GetBytes("theirs"), "theirs.bin", ct: Ct);

        var body = JsonNode.Parse(await fixture.Client.GetStringAsync($"{Route}/{doc.Id}", Ct))!.AsObject();
        body["file"]!["key"] = other.Key;
        using var put = await fixture.Client.PutAsync($"{Route}/{doc.Id}", JsonContent.Create(body), Ct);

        put.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await WireOwnedDocument.Get(doc.Id, Ct))!.File!.Key.Should().Be(doc.File!.Key);
        (await fixture.Storage.Exists("", other.Container!, other.Key, Ct)).Should().BeTrue();
    }

    // A replacement that omits the key keeps the stored reference instead of orphaning the object.
    [Fact]
    public async Task Put_that_omits_the_key_keeps_the_stored_reference()
    {
        await using var fixture = await Fixture.Start();
        var doc = await new WireOwnedDocument
        {
            File = await BlobRef.Store(Encoding.UTF8.GetBytes("mine"), "mine.bin", ct: Ct)
        }.Save(Ct);

        using var put = await fixture.Client.PutAsJsonAsync($"{Route}/{doc.Id}",
            new { id = doc.Id, file = new { name = "renamed.bin" } }, Ct);

        put.StatusCode.Should().Be(HttpStatusCode.OK, await put.Content.ReadAsStringAsync(Ct));
        var after = (await WireOwnedDocument.Get(doc.Id, Ct))!;
        after.File!.Key.Should().Be(doc.File!.Key);
        after.File.Container.Should().Be(doc.File.Container);
        (await fixture.Storage.Exists("", doc.File.Container!, doc.File.Key, Ct)).Should().BeTrue();
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly string _root;
        private readonly KoanWebTestHost _host;

        private Fixture(string root, KoanWebTestHost host)
        {
            _root = root;
            _host = host;
        }

        public HttpClient Client => _host.Client;
        public IStorageService Storage => _host.Services.GetRequiredService<IStorageService>();

        // Not async: KoanWebTestHost.Start pushes the AppHost scope into the calling flow, which an async method here
        // would discard on return, leaving the test's own Entity and BlobRef calls without a host.
        public static Task<Fixture> Start()
        {
            var root = Path.Combine(Path.GetTempPath(), "koan-blobref-reconcile-tests-" + Guid.NewGuid().ToString("n"));
            Directory.CreateDirectory(root);
            var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Koan:Data:Sources:Default:Adapter"] = "inmemory",
                ["Koan:Storage:Providers:Local:BasePath"] = root,
                ["Koan:Storage:DefaultProfile"] = "test",
                ["Koan:Storage:Profiles:test:Provider"] = "local",
                ["Koan:Storage:Profiles:test:Container"] = "media",
            };
            return Started(root, KoanWebTestHost.Start(settings: settings, ct: Ct));
        }

        private static async Task<Fixture> Started(string root, Task<KoanWebTestHost> host) => new(root, await host);

        public async ValueTask DisposeAsync()
        {
            await _host.DisposeAsync();
            try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }
            catch { /* best-effort temp cleanup */ }
        }
    }
}
