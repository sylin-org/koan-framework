using System.Text.Json.Nodes;
using Koan.Core.Diagnostics;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;
using Koan.Data.Core.Polymorphism;
using Koan.Tests.Data.Core.Support;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Data.Core.Specs.Model;

[Collection(nameof(RenamedFromAndSchemaBackfillSpec))]
[CollectionDefinition(nameof(RenamedFromAndSchemaBackfillSpec), DisableParallelization = true)]
public sealed class RenamedFromAndSchemaBackfillSpec
{
    [DataAdapter("json")]
    [StorageName("renamed_contacts_spec")]
    public sealed class RenamedContact : Entity
    {
        [RenamedFrom("FullName")]
        public string Name { get; set; } = "";

        [RenamedFrom("MailAddress")]
        public string Email { get; set; } = "";
    }

    [Fact]
    public void EntityShape_exposes_RenamedAliases_and_materializes_legacy_JSON_with_drift_fact()
    {
        var shape = EntityShape.For(typeof(RenamedContact));
        shape.HasRenamedMembers.Should().BeTrue();
        shape.GetPriorNames(nameof(RenamedContact.Name)).Should().Equal("FullName");
        shape.GetPriorNames(nameof(RenamedContact.Email)).Should().Equal("MailAddress");
        shape.GetPriorNames("Unknown").Should().BeEmpty();

        const string legacyJson = """{"id":"c-legacy","fullName":"Ada Lovelace","MailAddress":"ada@example.com"}""";
        var entity = (RenamedContact)EntityJsonSerialization.DeserializeDocument(legacyJson, typeof(RenamedContact));
        entity.Id.Should().Be("c-legacy");
        entity.Name.Should().Be("Ada Lovelace");
        entity.Email.Should().Be("ada@example.com");

        var savedJson = EntityJsonSerialization.SerializeDocument(entity);
        var savedObj = JsonNode.Parse(savedJson)!.AsObject();
        savedObj["name"]?.GetValue<string>().Should().Be("Ada Lovelace");
        savedObj["email"]?.GetValue<string>().Should().Be("ada@example.com");
        savedObj.ContainsKey("fullName").Should().BeFalse();
        savedObj.ContainsKey("MailAddress").Should().BeFalse();
    }

    [Fact]
    public async Task Schema_Backfill_migrates_only_legacy_rows_and_emits_schema_facts_without_degrading_health()
    {
        string jsonFilePath;
        var sharedRoot = Path.Combine(Path.GetTempPath(), "Koan-RenamedFromSpec", Guid.CreateVersion7().ToString("n"));
        Directory.CreateDirectory(sharedRoot);

        try
        {
            var settings = new Dictionary<string, string?>
            {
                ["Koan:Data:Json:DirectoryPath"] = sharedRoot
            };

            // Host 1: create storage file and discover its path.
            await using (var seedRuntime = await DataCoreRuntimeFixture.CreateAsync(extraSettings: settings))
            {
                await new RenamedContact { Id = "seed", Name = "Seed", Email = "seed@example.com" }.Save();
                jsonFilePath = Directory.GetFiles(sharedRoot, "*.json", SearchOption.AllDirectories).Single();
            }

            // Overwrite the JSON store file with mixed legacy + canonical rows.
            var rawRows = new JsonArray
            {
                new JsonObject
                {
                    ["id"] = "c-1",
                    ["fullName"] = "Ada Lovelace",
                    ["email"] = "ada@example.com"
                },
                new JsonObject
                {
                    ["id"] = "c-2",
                    ["name"] = "Grace Hopper",
                    ["email"] = "grace@example.com"
                },
                new JsonObject
                {
                    ["id"] = "c-3",
                    ["FullName"] = "Alan Turing",
                    ["mailAddress"] = "alan@example.com"
                }
            };
            await File.WriteAllTextAsync(jsonFilePath, rawRows.ToJsonString(), TestContext.Current.CancellationToken);

            // Host 2: run Schema.Backfill() against the mixed store.
            await using var runtime = await DataCoreRuntimeFixture.CreateAsync(extraSettings: settings);
            var facts = runtime.Services.GetRequiredService<IKoanRuntimeFacts>();

            var firstRun = await RenamedContact.Schema.Backfill(batchSize: 2, TestContext.Current.CancellationToken);
            firstRun.Scanned.Should().Be(3);
            firstRun.Migrated.Should().Be(2);
            firstRun.Skipped.Should().Be(1);
            firstRun.Provider.Should().Be("json");
            firstRun.Duration.Should().BeGreaterThanOrEqualTo(TimeSpan.Zero);

            var secondRun = await RenamedContact.Schema.Backfill(batchSize: 2, TestContext.Current.CancellationToken);
            secondRun.Scanned.Should().Be(3);
            secondRun.Migrated.Should().Be(0);
            secondRun.Skipped.Should().Be(3);

            var loaded1 = await RenamedContact.Get("c-1", TestContext.Current.CancellationToken);
            loaded1.Should().NotBeNull();
            loaded1!.Name.Should().Be("Ada Lovelace");

            var loaded3 = await RenamedContact.Get("c-3", TestContext.Current.CancellationToken);
            loaded3.Should().NotBeNull();
            loaded3!.Name.Should().Be("Alan Turing");
            loaded3.Email.Should().Be("alan@example.com");

            // Persisted JSON on disk now uses canonical keys only.
            var diskArray = JsonNode.Parse(await File.ReadAllTextAsync(jsonFilePath, TestContext.Current.CancellationToken))!.AsArray();
            foreach (var item in diskArray.OfType<JsonObject>())
            {
                item.ContainsKey("fullName").Should().BeFalse();
                item.ContainsKey("FullName").Should().BeFalse();
                item.ContainsKey("mailAddress").Should().BeFalse();
                item.ContainsKey("name").Should().BeTrue();
            }

            var currentFacts = facts.Current.Facts;
            currentFacts.Should().Contain(f =>
                f.Code == Koan.Data.Core.Infrastructure.Constants.Diagnostics.Codes.SchemaAliases
                && f.Kind == KoanFactKind.Capability
                && f.State == KoanFactState.Observed);
            currentFacts.Should().Contain(f =>
                f.Code == Koan.Data.Core.Infrastructure.Constants.Diagnostics.Codes.SchemaDrift
                && f.Kind == KoanFactKind.Capability
                && f.State == KoanFactState.Observed);
            currentFacts.Should().Contain(f =>
                f.Code == Koan.Data.Core.Infrastructure.Constants.Diagnostics.Codes.SchemaBackfill
                && f.Kind == KoanFactKind.Capability
                && f.State == KoanFactState.Healthy);

            // Drift/alias/backfill facts are Capability/Observed|Healthy and never degrade readiness.
            currentFacts.Where(f => f.Code.StartsWith("koan.data.schema.", StringComparison.Ordinal))
                .Should().OnlyContain(f => f.Kind == KoanFactKind.Capability && f.State != KoanFactState.CollectionFailed);
        }
        finally
        {
            try
            {
                if (Directory.Exists(sharedRoot))
                    Directory.Delete(sharedRoot, recursive: true);
            }
            catch
            {
                // best effort cleanup
            }
        }
    }
}
