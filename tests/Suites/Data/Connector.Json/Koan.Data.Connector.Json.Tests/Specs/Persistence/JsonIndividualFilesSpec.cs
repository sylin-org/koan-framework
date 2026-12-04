using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Data.Abstractions.Capabilities;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.Json.Tests.Specs.Persistence;

public sealed class JsonIndividualFilesSpec
{
    [Fact]
    public async Task Configured_path_gives_each_entity_one_independent_file_and_observes_external_edits()
    {
        var root = TempRoot("placement");
        try
        {
            await using var host = await Boot(root, "{id}/article.json");
            using var hostScope = AppHost.PushScope(host.Services);

            await new IndividualArticle { Id = "first-draft", Title = "First" }.Save();
            await new IndividualArticle { Id = "second-draft", Title = "Second" }.Save();

            var firstPath = Path.Combine(root, "first-draft", "article.json");
            var secondPath = Path.Combine(root, "second-draft", "article.json");
            File.Exists(firstPath).Should().BeTrue();
            File.Exists(secondPath).Should().BeTrue();
            JsonNode.Parse(await File.ReadAllTextAsync(firstPath))!.GetValueKind().Should().Be(JsonValueKind.Object);

            var mediaPath = Path.Combine(root, "first-draft", "media", "keep.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(mediaPath)!);
            await File.WriteAllTextAsync(mediaPath, "owned by the application");

            // Individual mode has no warm record snapshot: a Git checkout or another local file editor is visible on
            // the next read in this same host.
            var external = JsonNode.Parse(await File.ReadAllTextAsync(firstPath))!.AsObject();
            external["title"] = "Externally edited";
            await File.WriteAllTextAsync(firstPath, external.ToJsonString());
            (await IndividualArticle.Get("first-draft"))!.Title.Should().Be("Externally edited");

            (await IndividualArticle.Remove("first-draft")).Should().BeTrue();
            File.Exists(firstPath).Should().BeFalse();
            File.Exists(mediaPath).Should().BeTrue("the JSON adapter owns the Entity file, not sibling media");
            File.Exists(secondPath).Should().BeTrue();
            (await IndividualArticle.All()).Should().ContainSingle(article => article.Id == "second-draft");
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Extension_data_preserves_imported_unknown_properties_across_read_write()
    {
        var root = TempRoot("metadata");
        var path = Path.Combine(root, "imported", "article.json");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(
                path,
                """{"id":"imported","title":"Before","corpus":"legacy","arbitrary":{"rank":7}}""");

            await using var host = await Boot(root, "{id}/article.json");
            using var hostScope = AppHost.PushScope(host.Services);

            var article = (await IndividualArticle.Get("imported"))!;
            article.Metadata["corpus"].GetString().Should().Be("legacy");
            article.Metadata["arbitrary"].GetProperty("rank").GetInt32().Should().Be(7);

            article.Title = "After";
            await article.Save();

            var persisted = JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
            persisted["title"]!.GetValue<string>().Should().Be("After");
            persisted["corpus"]!.GetValue<string>().Should().Be("legacy");
            persisted["arbitrary"]!["rank"]!.GetValue<int>().Should().Be(7);
            persisted.Any(p => string.Equals(p.Key, nameof(IndividualArticle.Metadata), StringComparison.OrdinalIgnoreCase))
                .Should().BeFalse("JsonExtensionData remains top-level rather than adding a metadata wrapper");
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Unsafe_identity_is_encoded_inside_the_root_and_unsafe_template_fails_correctively()
    {
        var safeRoot = TempRoot("safe-identity");
        try
        {
            await using var host = await Boot(safeRoot, "{id}/article.json");
            using var hostScope = AppHost.PushScope(host.Services);

            await new IndividualArticle { Id = "../Draft", Title = "Contained" }.Save();
            await new IndividualArticle { Id = "con", Title = "Portable" }.Save();
            var files = Directory.EnumerateFiles(safeRoot, "article.json", SearchOption.AllDirectories).ToArray();
            files.Should().HaveCount(2);
            files.Should().OnlyContain(path => Path.GetFullPath(path).StartsWith(Path.GetFullPath(safeRoot)));
            files.Should().OnlyContain(path => !Path.GetRelativePath(safeRoot, path).StartsWith(".."));
            (await IndividualArticle.Get("../Draft"))!.Title.Should().Be("Contained");
            (await IndividualArticle.Get("con"))!.Title.Should().Be("Portable");
        }
        finally
        {
            Delete(safeRoot);
        }

        var unsafeRoot = TempRoot("unsafe-template");
        try
        {
            await using var host = await Boot(unsafeRoot, "../{id}.json");
            using var hostScope = AppHost.PushScope(host.Services);

            await FluentActions.Invoking(() =>
                    new IndividualArticle { Id = "escape", Title = "Rejected" }.Save())
                .Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("*IndividualFilePath*relative*{id}*");
        }
        finally
        {
            Delete(unsafeRoot);
        }
    }

    [Fact]
    public async Task Individual_layout_uses_default_storage_path_and_does_not_claim_aggregate_bulk_writes()
    {
        var root = TempRoot("defaults");
        try
        {
            await using var host = await Boot(root, individualFilePath: null);
            using var hostScope = AppHost.PushScope(host.Services);

            await new IndividualArticle { Id = "one", Title = "One" }.Save();
            var path = Directory.EnumerateFiles(root, "*.json", SearchOption.AllDirectories)
                .Should().ContainSingle().Subject;
            Path.GetDirectoryName(path).Should().NotBe(Path.GetFullPath(root));

            var repository = host.Services.GetRequiredService<IDataService>()
                .GetRepository<IndividualArticle, string>();
            var capabilities = DataCaps.Describe(repository, repository.GetType().Name);
            capabilities.Has(DataCaps.Write.BulkUpsert).Should().BeTrue();
            capabilities.Has(DataCaps.Write.BulkDelete).Should().BeTrue();
            capabilities.Has(DataCaps.Query.FilterExecution).Should().BeTrue();
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Storage_token_isolates_partitions_and_omitting_it_fails_closed_when_partitioned()
    {
        var isolatedRoot = TempRoot("partitioned");
        try
        {
            await using var host = await Boot(isolatedRoot, individualFilePath: null);
            using var hostScope = AppHost.PushScope(host.Services);

            await IndividualArticle.Upsert(
                new IndividualArticle { Id = "shared", Title = "Draft" },
                "draft");
            await IndividualArticle.Upsert(
                new IndividualArticle { Id = "shared", Title = "Published" },
                "published");

            (await IndividualArticle.Get("shared", "draft"))!.Title.Should().Be("Draft");
            (await IndividualArticle.Get("shared", "published"))!.Title.Should().Be("Published");
            Directory.EnumerateFiles(isolatedRoot, "*.json", SearchOption.AllDirectories)
                .Should().HaveCount(2);
        }
        finally
        {
            Delete(isolatedRoot);
        }

        var unqualifiedRoot = TempRoot("partition-rejected");
        try
        {
            await using var host = await Boot(unqualifiedRoot, "{id}/article.json");
            using var hostScope = AppHost.PushScope(host.Services);

            await FluentActions.Invoking(() => IndividualArticle.Upsert(
                    new IndividualArticle { Id = "shared", Title = "Rejected" },
                    "draft"))
                .Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("*omits*{storage}*cannot isolate partition*");
        }
        finally
        {
            Delete(unqualifiedRoot);
        }
    }

    [Fact]
    public async Task Conditional_remove_enforces_readonly_policy_and_deletes_only_matching_file()
    {
        var root = TempRoot("conditional-remove");
        try
        {
            await using (var rw = await Boot(root, "{id}/article.json"))
            {
                using var rwScope = AppHost.PushScope(rw.Services);
                await new IndividualArticle { Id = "kept", Title = "Keep" }.Save();
                await new IndividualArticle { Id = "drop", Title = "Drop" }.Save();

                var repo = (Koan.Data.Abstractions.IConditionalDeleteRepository<IndividualArticle, string>)
                    rw.Services.GetRequiredService<IDataService>()
                        .GetRepository<IndividualArticle, string>();

                (await repo.ConditionalDelete("drop",
                        Koan.Data.Abstractions.Filtering.Filter.Eq(nameof(IndividualArticle.Title), "Other")))
                    .Should().BeFalse();
                File.Exists(Path.Combine(root, "drop", "article.json")).Should().BeTrue();

                (await repo.ConditionalDelete("drop",
                        Koan.Data.Abstractions.Filtering.Filter.Eq(nameof(IndividualArticle.Title), "Drop")))
                    .Should().BeTrue();
                File.Exists(Path.Combine(root, "drop", "article.json")).Should().BeFalse();
                File.Exists(Path.Combine(root, "kept", "article.json")).Should().BeTrue();
            }

            await using var ro = await KoanIntegrationHost.Configure()
                .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
                {
                    ["Koan:Environment"] = "Test",
                    ["Koan:Orchestration:ForceOrchestrationMode"] = "Standalone",
                    ["Koan:Data:Sources:Default:Adapter"] = "json",
                    ["Koan:Data:Sources:Default:Access"] = "ReadOnly",
                    ["Koan:Data:Sources:Default:json:DirectoryPath"] = root,
                    ["Koan:Data:Sources:Default:json:Layout"] = nameof(JsonStorageLayout.IndividualFiles),
                    ["Koan:Data:Sources:Default:json:IndividualFilePath"] = "{id}/article.json"
                })
                .ConfigureServices(static services => services.AddKoan())
                .Start(TestContext.Current.CancellationToken);
            using var roScope = AppHost.PushScope(ro.Services);

            var roRepo = (Koan.Data.Abstractions.IConditionalDeleteRepository<IndividualArticle, string>)
                ro.Services.GetRequiredService<IDataService>()
                    .GetRepository<IndividualArticle, string>();
            await FluentActions.Invoking(() => roRepo.ConditionalDelete("kept",
                    Koan.Data.Abstractions.Filtering.Filter.Eq(nameof(IndividualArticle.Title), "Keep")))
                .Should().ThrowAsync<Koan.Data.Abstractions.Sources.DataSourcePolicyException>();
            File.Exists(Path.Combine(root, "kept", "article.json")).Should().BeTrue();
        }
        finally
        {
            Delete(root);
        }
    }

    private static Task<IntegrationHost> Boot(string root, string? individualFilePath)
    {
        var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Koan:Environment"] = "Test",
            ["Koan:Orchestration:ForceOrchestrationMode"] = "Standalone",
            ["Koan:Data:Sources:Default:Adapter"] = "json",
            ["Koan:Data:Sources:Default:json:DirectoryPath"] = root,
            ["Koan:Data:Sources:Default:json:Layout"] = nameof(JsonStorageLayout.IndividualFiles)
        };
        if (individualFilePath is not null)
            settings["Koan:Data:Sources:Default:json:IndividualFilePath"] = individualFilePath;

        return KoanIntegrationHost.Configure()
            .WithSettings(settings)
            .ConfigureServices(static services => services.AddKoan())
            .Start(TestContext.Current.CancellationToken);
    }

    private static string TempRoot(string purpose) =>
        Path.Combine(Path.GetTempPath(), $"koan-json-individual-{purpose}-{Guid.CreateVersion7():N}");

    private static void Delete(string root)
    {
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }

    private sealed class IndividualArticle : Entity
    {
        public string Title { get; set; } = "";

        [JsonExtensionData]
        public IDictionary<string, JsonElement> Metadata { get; set; } =
            new Dictionary<string, JsonElement>(StringComparer.Ordinal);
    }
}
