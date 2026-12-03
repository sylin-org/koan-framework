using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Connector.CouchDb;
using Koan.Data.Connector.CouchDb.Runtime;
using Koan.Data.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Koan.Data.Connector.CouchDb.Tests.Specs;

/// <summary>
/// Non-Docker unit tests for CouchDB database naming injectivity, identity guards,
/// bulk write deduplication/scope checks, and complete-outcome batch semantics.
/// </summary>
public sealed partial class CouchDbBatchAndNamingUnitSpec
{
    private const string DbNamePattern = "^[a-z][a-z0-9_$()+/-]*$";

    [GeneratedRegex(DbNamePattern, RegexOptions.CultureInvariant)]
    private static partial Regex LegalCouchDbDatabaseRegex();

    public sealed class UnitDoc : Entity<string>
    {
        public string Title { get; set; } = string.Empty;
    }

    [Fact]
    public void DatabaseFor_is_injective_and_always_produces_legal_bounded_names()
    {
        // Prefix/collection boundary collisions
        var boundaryA = CouchDbRepository<UnitDoc, string>.DatabaseFor("orders_v1", "acme");
        var boundaryB = CouchDbRepository<UnitDoc, string>.DatabaseFor("v1", "acme_orders");
        boundaryA.Should().NotBe(boundaryB);

        var swappedA = CouchDbRepository<UnitDoc, string>.DatabaseFor("acme", "orders_v1");
        var swappedB = CouchDbRepository<UnitDoc, string>.DatabaseFor("acme_orders", "v1");
        swappedA.Should().NotBe(swappedB);

        // Punctuation collapse collisions
        var hashSep = CouchDbRepository<UnitDoc, string>.DatabaseFor("orders#tenant_a", "koan");
        var dotSep = CouchDbRepository<UnitDoc, string>.DatabaseFor("orders.tenant_a", "koan");
        var underscoreSep = CouchDbRepository<UnitDoc, string>.DatabaseFor("orders_tenant_a", "koan");
        new[] { hashSep, dotSep, underscoreSep }.Should().OnlyHaveUniqueItems();

        // Case-folding collisions
        var pascal = CouchDbRepository<UnitDoc, string>.DatabaseFor("Order", "koan");
        var lower = CouchDbRepository<UnitDoc, string>.DatabaseFor("order", "koan");
        pascal.Should().NotBe(lower);

        // Non-ASCII Unicode, leading underscore/digit, empty, and >200-char inputs
        var unicode = CouchDbRepository<UnitDoc, string>.DatabaseFor("café", "koan");
        var unicodeAscii = CouchDbRepository<UnitDoc, string>.DatabaseFor("cafe", "koan");
        unicode.Should().NotBe(unicodeAscii);

        var leadingUnderscore = CouchDbRepository<UnitDoc, string>.DatabaseFor("_app", "");
        var leadingDigit = CouchDbRepository<UnitDoc, string>.DatabaseFor("9app", "");
        var onlyUnderscores = CouchDbRepository<UnitDoc, string>.DatabaseFor("___", "___");
        var longPrefix = new string('p', 220);
        var longCollectionA = new string('c', 220) + "_a";
        var longCollectionB = new string('c', 220) + "_b";
        var veryLongA = CouchDbRepository<UnitDoc, string>.DatabaseFor(longCollectionA, longPrefix);
        var veryLongB = CouchDbRepository<UnitDoc, string>.DatabaseFor(longCollectionB, longPrefix);
        veryLongA.Should().NotBe(veryLongB);

        var all = new[]
        {
            boundaryA, boundaryB, swappedA, swappedB,
            hashSep, dotSep, underscoreSep,
            pascal, lower,
            unicode, unicodeAscii,
            leadingUnderscore, leadingDigit, onlyUnderscores,
            veryLongA, veryLongB
        };

        foreach (var name in all)
        {
            name.Length.Should().BeLessThanOrEqualTo(128, $"'{name}' must respect CouchDB max length");
            LegalCouchDbDatabaseRegex().IsMatch(name).Should().BeTrue($"'{name}' must match {DbNamePattern}");
        }
    }

    [Fact]
    public void IdentityId_rejects_null_and_empty_document_ids()
    {
        using var provider = BuildDataCoreServices(new StubCouchDbHandler()).BuildServiceProvider();
        var plan = new CouchDbEntityPlan<UnitDoc, string>(provider);

        var nullKey = () => plan.IdentityId((string)null!);
        nullKey.Should().Throw<ArgumentNullException>();

        var emptyKey = () => plan.IdentityId(string.Empty);
        emptyKey.Should().Throw<ArgumentException>().WithMessage("*_id cannot be empty*");

        var emptyEntity = () => plan.IdentityId(new UnitDoc { Id = string.Empty });
        emptyEntity.Should().Throw<ArgumentException>().WithMessage("*_id cannot be empty*");
    }

    [Fact]
    public async Task ReadOnly_DataSourcePlan_refuses_Batch_Save_before_issuing_any_HTTP_calls()
    {
        var handler = new StubCouchDbHandler();
        var readOnlyPlan = new DataSourcePlan(
            "ro",
            "couchdb",
            StorageLifecycle.External,
            DataSourceAccess.ReadOnly,
            "route-ro",
            "conn-ro");
        await using var services = BuildDataCoreServices(handler).BuildServiceProvider();
        var repo = CreateDirectRepository(services, readOnlyPlan);

        var act = () => repo.CreateBatch()
            .Add(new UnitDoc { Id = "doc-1", Title = "blocked" })
            .Save();

        await act.Should().ThrowAsync<DataSourcePolicyException>();
        handler.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Cross_tenant_ManagedFieldWriteScope_refuses_overwriting_or_deleting_other_tenants_docs_in_Batch_Save()
    {
        var handler = new StubCouchDbHandler();
        handler.Seed("their-write", rev: "1-a", doc: new JsonObject
        {
            ["_id"] = "their-write",
            ["_rev"] = "1-a",
            ["title"] = "tenant-b-owned",
            ["koan"] = new JsonObject { ["_tenant"] = "tenant-b" }
        });
        handler.Seed("their-mutate", rev: "1-b", doc: new JsonObject
        {
            ["_id"] = "their-mutate",
            ["_rev"] = "1-b",
            ["title"] = "tenant-b-owned",
            ["koan"] = new JsonObject { ["_tenant"] = "tenant-b" }
        });
        handler.Seed("their-delete", rev: "1-c", doc: new JsonObject
        {
            ["_id"] = "their-delete",
            ["_rev"] = "1-c",
            ["title"] = "tenant-b-owned",
            ["koan"] = new JsonObject { ["_tenant"] = "tenant-b" }
        });

        await using var services = BuildDataCoreServices(handler).BuildServiceProvider();
        var repo = CreateDirectRepository(services);
        var tenantAScope = new Dictionary<string, object?> { ["_tenant"] = "tenant-a" };

        using (ManagedFieldWriteScope.Enter(tenantAScope))
        {
            var overwriteAct = () => repo.CreateBatch()
                .Update(new UnitDoc { Id = "their-write", Title = "hijacked" })
                .Save();
            await overwriteAct.Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("*cross-scope*");

            var mutateAct = () => repo.CreateBatch()
                .Update("their-mutate", doc => doc.Title = "hijacked")
                .Save();
            await mutateAct.Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("*cross-scope*");

            var deleteAct = () => repo.CreateBatch()
                .Delete("their-delete")
                .Save();
            await deleteAct.Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("*cross-scope*");
        }

        handler.BulkDocsCallCount.Should().Be(0);
    }

    [Fact]
    public async Task Missing_delete_ids_return_CompleteItemOutcomes_without_BulkDocs_or_BatchReceiptRejectedException()
    {
        var handler = new StubCouchDbHandler();
        handler.Seed("present-1", rev: "1-p", doc: new JsonObject
        {
            ["_id"] = "present-1",
            ["_rev"] = "1-p",
            ["title"] = "keep"
        });

        var services = BuildDataCoreServices(handler);
        await using var provider = services.BuildServiceProvider();
        var repo = provider.GetRequiredService<IDataService>().GetRepository<UnitDoc, string>();

        // All-missing delete batch wrapped by RepositoryFacade: must return Missing and skip _bulk_docs.
        var allMissing = await repo.CreateBatch()
            .Delete("missing-1")
            .Delete("missing-2")
            .Save();

        allMissing.Deleted.Should().Be(0);
        allMissing.HasCompleteItemOutcomes.Should().BeTrue();
        allMissing.Items.Should().Equal(
            new BatchItemResult(0, BatchOperation.Delete, BatchItemOutcome.Missing),
            new BatchItemResult(1, BatchOperation.Delete, BatchItemOutcome.Missing));
        handler.BulkDocsCallCount.Should().Be(0);

        // Mixed missing, existing, and duplicate delete slots through RepositoryFacade.
        var mixed = await repo.CreateBatch()
            .Add(new UnitDoc { Id = "added-1", Title = "one" })
            .Delete("missing-3")
            .Delete("present-1")
            .Delete("present-1")
            .Save();

        mixed.Added.Should().Be(1);
        mixed.Deleted.Should().Be(1);
        mixed.HasCompleteItemOutcomes.Should().BeTrue();
        mixed.Items.Should().Equal(
            new BatchItemResult(0, BatchOperation.Add, BatchItemOutcome.Applied),
            new BatchItemResult(1, BatchOperation.Delete, BatchItemOutcome.Missing),
            new BatchItemResult(2, BatchOperation.Delete, BatchItemOutcome.Applied),
            new BatchItemResult(3, BatchOperation.Delete, BatchItemOutcome.Missing));
        handler.BulkDocsCallCount.Should().Be(2);
    }

    [Fact]
    public async Task Missing_mutation_target_throws_BatchMutationTargetNotFoundException_before_writes()
    {
        var handler = new StubCouchDbHandler();
        handler.Seed("existing-1", rev: "1-e", doc: new JsonObject
        {
            ["_id"] = "existing-1",
            ["_rev"] = "1-e",
            ["title"] = "before"
        });

        await using var services = BuildDataCoreServices(handler).BuildServiceProvider();
        var repo = CreateDirectRepository(services);

        var act = () => repo.CreateBatch()
            .Add(new UnitDoc { Id = "add-1", Title = "new" })
            .Update("existing-1", doc => doc.Title = "after")
            .Update("missing-target", doc => doc.Title = "never")
            .Save();

        var ex = (await act.Should().ThrowAsync<BatchMutationTargetNotFoundException>()).Which;
        ex.OperationIndex.Should().Be(1);
        handler.BulkDocsCallCount.Should().Be(0);
    }

    [Fact]
    public async Task BulkPut_reuses_all_docs_payload_without_N_plus_1_or_duplicate_key_crash()
    {
        var handler = new StubCouchDbHandler();
        handler.Seed("dup-1", rev: "1-d", doc: new JsonObject
        {
            ["_id"] = "dup-1",
            ["_rev"] = "1-d",
            ["title"] = "initial",
            ["koan"] = new JsonObject { ["_tenant"] = "tenant-a" }
        });

        await using var services = BuildDataCoreServices(handler).BuildServiceProvider();
        var repo = CreateDirectRepository(services);

        using (ManagedFieldWriteScope.Enter(new Dictionary<string, object?> { ["_tenant"] = "tenant-b" }))
        {
            var scopedAct = () => repo.UpsertMany([new UnitDoc { Id = "dup-1", Title = "hijack" }]);
            await scopedAct.Should().ThrowAsync<InvalidOperationException>().WithMessage("*cross-scope*");
        }
        handler.SingleGetCount.Should().Be(0);
        handler.BulkDocsCallCount.Should().Be(0);

        using (ManagedFieldWriteScope.Enter(new Dictionary<string, object?> { ["_tenant"] = "tenant-a" }))
        {
            var count = await repo.UpsertMany(
            [
                new UnitDoc { Id = "dup-1", Title = "first" },
                new UnitDoc { Id = "dup-1", Title = "second" }
            ]);
            count.Should().Be(2);
        }

        handler.SingleGetCount.Should().Be(0);
        handler.BulkDocsCallCount.Should().Be(1);
    }

    private static CouchDbRepository<UnitDoc, string> CreateDirectRepository(
        IServiceProvider services,
        DataSourcePlan? plan = null)
    {
        var route = new CouchDbRoute(
            "Default",
            "http://localhost:5984",
            UserId: null,
            Password: null,
            DatabasePrefix: "koan",
            Policy: plan ?? DataSourcePlan.Default);
        var clients = services.GetRequiredService<CouchDbClientManager>();
        return new CouchDbRepository<UnitDoc, string>(services, route, clients, mapping: null,
            new CouchDbAdapterFactory());
    }

    private static ServiceCollection BuildDataCoreServices(StubCouchDbHandler handler)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Koan:Data:Sources:Default:Adapter"] = "couchdb",
                ["Koan:Data:Sources:Default:ConnectionString"] = "http://localhost:5984",
                ["Koan:Data:CouchDb:Database"] = "koan"
            })
            .Build();

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddKoanDataCore();
        services.Replace(ServiceDescriptor.Singleton(new CouchDbClientManager(
            route => new CouchDbClient(route.Endpoint, handler, route.UserId, route.Password))));
        return services;
    }

    private sealed class StubCouchDbHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, JsonObject> _docs = new(StringComparer.Ordinal);
        private int _revSequence = 1;

        public List<(HttpMethod Method, string Path)> Requests { get; } = [];
        public int BulkDocsCallCount { get; private set; }
        public int SingleGetCount { get; private set; }

        public void Seed(string id, string rev, JsonObject doc)
        {
            var clone = (JsonObject)doc.DeepClone();
            clone["_id"] = id;
            clone["_rev"] = rev;
            _docs[id] = clone;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? string.Empty;
            Requests.Add((request.Method, path));

            if (request.Method == HttpMethod.Get && path.Count(static c => c == '/') == 1)
            {
                return JsonResponse(HttpStatusCode.OK, new JsonObject { ["db_name"] = path.TrimStart('/') });
            }

            if (request.Method == HttpMethod.Get && path.Count(static c => c == '/') >= 2 && !path.EndsWith("/_all_docs", StringComparison.Ordinal))
            {
                SingleGetCount++;
                var id = Uri.UnescapeDataString(path[(path.LastIndexOf('/') + 1)..]);
                return _docs.TryGetValue(id, out var found)
                    ? JsonResponse(HttpStatusCode.OK, (JsonObject)found.DeepClone())
                    : JsonResponse(HttpStatusCode.NotFound, new JsonObject { ["error"] = "not_found", ["reason"] = "missing" });
            }

            if (request.Method == HttpMethod.Post && path.EndsWith("/_all_docs", StringComparison.Ordinal))
            {
                var bodyText = await request.Content!.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                var body = JsonNode.Parse(bodyText)!.AsObject();
                var keys = body["keys"]?.AsArray().Select(static k => k!.GetValue<string>()).ToArray() ?? [];
                var rows = new JsonArray();
                foreach (var key in keys)
                {
                    if (_docs.TryGetValue(key, out var stored))
                    {
                        rows.Add(new JsonObject
                        {
                            ["id"] = key,
                            ["key"] = key,
                            ["value"] = new JsonObject { ["rev"] = stored["_rev"]!.GetValue<string>() },
                            ["doc"] = stored.DeepClone()
                        });
                    }
                    else
                    {
                        rows.Add(new JsonObject
                        {
                            ["key"] = key,
                            ["error"] = "not_found"
                        });
                    }
                }
                return JsonResponse(HttpStatusCode.OK, new JsonObject { ["rows"] = rows });
            }

            if (request.Method == HttpMethod.Post && path.EndsWith("/_bulk_docs", StringComparison.Ordinal))
            {
                BulkDocsCallCount++;
                var bodyText = await request.Content!.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                var body = JsonNode.Parse(bodyText)!.AsObject();
                var docs = body["docs"]?.AsArray().OfType<JsonObject>().ToArray() ?? [];
                var results = new JsonArray();
                foreach (var doc in docs)
                {
                    var id = doc["_id"]!.GetValue<string>();
                    var deleted = doc.TryGetPropertyValue("_deleted", out var delNode) && delNode is JsonValue delVal && delVal.TryGetValue<bool>(out var isDel) && isDel;
                    var nextRev = $"{++_revSequence}-stub";
                    if (deleted)
                    {
                        _docs.Remove(id);
                    }
                    else
                    {
                        var stored = (JsonObject)doc.DeepClone();
                        stored["_rev"] = nextRev;
                        _docs[id] = stored;
                    }
                    results.Add(new JsonObject
                    {
                        ["ok"] = true,
                        ["id"] = id,
                        ["rev"] = nextRev
                    });
                }
                return JsonResponse(HttpStatusCode.Created, results);
            }

            return JsonResponse(HttpStatusCode.NotFound, new JsonObject { ["error"] = "not_found" });
        }

        private static HttpResponseMessage JsonResponse(HttpStatusCode status, JsonNode payload) =>
            new(status)
            {
                Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
            };
    }
}
