using System.Security.Cryptography;
using System.Text;
using AwesomeAssertions;
using Koan.Core;
using Koan.Core.Nodes;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core;
using Koan.Storage.Abstractions;
using Koan.Storage.Connector.Local;
using Koan.Storage.Connector.Local.Infrastructure;
using Koan.Testing;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Koan.Storage.Catalogue.Tests;

/// <summary>
/// The Entity catalogue of instances (ARCH-0151, storage section 13; card ST9) on a real <c>AddKoan()</c> host over
/// Local with InMemory data: a container is listed from the store until its rebuild completes, then from the catalogue,
/// with content type and hash; the layer's writes and deletes keep it in step; a host with no catalogue rebuilds it from
/// the store; the catalogue is kept because data elected a default source that serves, and without one no row is kept and the store answers.
/// </summary>
public sealed class StorageCatalogueSpec : IAsyncDisposable
{
    private const string Profile = "docs";
    private const string Docs = "docs";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "koan-catalogue", Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _time = new(DateTimeOffset.UtcNow);
    private readonly List<IntegrationHost> _hosts = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        foreach (var host in _hosts) await host.DisposeAsync();
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task A_container_is_listed_from_the_store_until_its_rebuild_completes_then_from_the_catalogue()
    {
        var host = await Host();
        using var _ = host.Enter();
        await Put(host, "a.txt", "alpha", "text/plain");
        await Put(host, "b.json", "{}", "application/json");

        (await Keys(host)).Should().BeEquivalentTo(["a.txt", "b.json"], "the store answers while the container is rebuilt");
        await Current(host);

        // Removed behind the layer's back: the catalogue does not see it (the recorded limit), which shows who answers.
        var local = host.Services.GetServices<IBlobStore>().Single(store => store.Name == LocalStorageConstants.ProviderName);
        await local.Delete(local.Names.Container(Docs), local.Names.Key("a.txt"), Ct);

        var listed = await List(host);
        listed.Select(static item => item.Key).Should().BeEquivalentTo(["a.txt", "b.json"]);
        listed.Single(static item => item.Key == "b.json").ContentType.Should().Be("application/json");
        listed.Single(static item => item.Key == "b.json").ContentHash.Should().Be(Sha256("{}"));
        listed.Should().OnlyContain(static item => !string.IsNullOrEmpty(item.ETag));
    }

    [Fact]
    public async Task Writes_and_deletes_through_the_layer_keep_a_current_container_in_step()
    {
        var host = await Host();
        using var _ = host.Enter();
        await Put(host, "kept.txt", "kept", "text/plain");
        await Keys(host);
        await Current(host);

        await Put(host, "new.md", "# new", "text/markdown");
        (await Storage(host).Delete(Profile, Docs, "kept.txt", Ct)).Should().BeTrue();

        var listed = await List(host);
        listed.Select(static item => item.Key).Should().Equal("new.md");
        listed[0].ContentType.Should().Be("text/markdown");
        listed[0].ContentHash.Should().Be(Sha256("# new"));

        var fast = await List(host, StorageListing.Fast);
        fast.Should().ContainSingle().Which.ContentType.Should().BeNull("a fast listing states no content type");
    }

    [Fact]
    public async Task A_host_with_no_catalogue_rebuilds_it_from_the_store_with_the_hashes_the_store_states()
    {
        var first = await Host();
        using (first.Enter())
        {
            await Put(first, "one.txt", "one", "text/plain");
            await Put(first, "nested/two.txt", "two", "text/plain");
        }

        // A second host over the same directory, with its own (empty) InMemory data: the catalogue is missing.
        var second = await Host();
        using var _ = second.Enter();
        (await Keys(second)).Should().BeEquivalentTo(["one.txt", "nested/two.txt"]);
        await Current(second);

        var listed = await List(second, prefix: "nested/");
        listed.Should().ContainSingle().Which.ContentHash.Should().Be(Sha256("two"), "Local states the hash it holds");
    }

    [Fact]
    public async Task The_catalogue_is_kept_because_data_elected_a_default_source_that_serves()
    {
        var host = await Host();
        var graph = host.Services.GetRequiredService<AdapterGraph>();
        var defaults = graph.Nodes.Where(static node => node.Capabilities.Has(typeof(IDataDefaultSource))).ToList();
        defaults.Should().ContainSingle("data declares the node of the default it elected");
        defaults[0].Status.Serves.Should().BeTrue();
        host.Services.GetRequiredService<StorageCatalogue>().Active.Should().BeTrue();
    }

    [Fact]
    public async Task Without_a_default_source_serving_nothing_is_kept_and_the_store_answers()
    {
        // A graph with no data default source: the catalogue keeps no row and answers no listing, so the layer lists the
        // store. Nothing reaches data, which this graph does not have.
        using var graph = new AdapterGraph(_time);
        var catalogue = new StorageCatalogue(graph);
        var local = new LocalStorageProvider(
            Microsoft.Extensions.Options.Options.Create(new LocalStorageOptions { BasePath = Path.Combine(_root, "alone") }), _time);
        var store = (IBlobStore)local;
        var container = store.Names.Container(Docs);
        var key = store.Names.Key("plain.txt");

        catalogue.Active.Should().BeFalse();
        await catalogue.Written(store, "storage:local", container, key, 5, "text/plain", Sha256("plain"), WrittenObject.Unstated, Ct);
        await catalogue.Deleted(store, "storage:local", container, key, Ct);
        (await catalogue.Listing(store, "storage:local", container, null, Ct)).Should().BeNull("the store answers");
        catalogue.Note("storage:local", store).Should().BeNull();
    }

    // ---- host ----

    private async Task<IntegrationHost> Host()
    {
        var builder = KoanIntegrationHost.Configure()
            .WithSetting("Koan:Storage:DefaultProfile", Profile)
            .WithSetting($"Koan:Storage:Profiles:{Profile}:Provider", LocalStorageConstants.ProviderName)
            .WithSetting($"Koan:Storage:Profiles:{Profile}:Container", Docs)
            .WithSetting($"{LocalStorageConstants.Configuration.Section}:{LocalStorageConstants.Configuration.Keys.BasePath}", _root)
            .ConfigureServices(services =>
            {
                services.AddSingleton<TimeProvider>(_time);
                services.AddKoan();
            });
        var host = await builder.Start(Ct);
        _hosts.Add(host);
        return host;
    }

    private static IStorageService Storage(IntegrationHost host) => host.Services.GetRequiredService<IStorageService>();

    // Until the container's rebuild has completed: the clock moves in steps while the worker lists the store.
    private async Task Current(IntegrationHost host)
    {
        var id = StoredContainer.IdOf($"storage:{LocalStorageConstants.ProviderName}", Docs);
        await _time.AdvanceUntil(
            async () => (await StoredContainer.Get(id, Ct))?.State == StoredContainerState.Current,
            TimeSpan.FromMilliseconds(100),
            TimeSpan.FromMinutes(10),
            Ct);
    }

    private static Task<StorageObject> Put(IntegrationHost host, string key, string text, string contentType)
        => Storage(host).Put(Profile, Docs, key, new MemoryStream(Encoding.UTF8.GetBytes(text)), contentType, Ct);

    private static async Task<List<StorageObjectInfo>> List(IntegrationHost host, StorageListing listing = StorageListing.Complete, string? prefix = null)
    {
        var items = new List<StorageObjectInfo>();
        await foreach (var item in Storage(host).ListObjects(Profile, Docs, prefix, listing, Ct)) items.Add(item);
        return items;
    }

    private static async Task<List<string>> Keys(IntegrationHost host) => (await List(host)).Select(static item => item.Key).ToList();

    private static string Sha256(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
