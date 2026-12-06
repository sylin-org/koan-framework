using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Koan.Core;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.AdapterSurface.TestKit;
using Koan.Data.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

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
        var boundaryA = CouchDbEndpoint.DatabaseFor("orders_v1", "acme");
        var boundaryB = CouchDbEndpoint.DatabaseFor("v1", "acme_orders");
        boundaryA.Should().NotBe(boundaryB);

        var swappedA = CouchDbEndpoint.DatabaseFor("acme", "orders_v1");
        var swappedB = CouchDbEndpoint.DatabaseFor("acme_orders", "v1");
        swappedA.Should().NotBe(swappedB);

        // Punctuation collapse collisions
        var hashSep = CouchDbEndpoint.DatabaseFor("orders#tenant_a", "koan");
        var dotSep = CouchDbEndpoint.DatabaseFor("orders.tenant_a", "koan");
        var underscoreSep = CouchDbEndpoint.DatabaseFor("orders_tenant_a", "koan");
        new[] { hashSep, dotSep, underscoreSep }.Should().OnlyHaveUniqueItems();

        // Case-folding collisions
        var pascal = CouchDbEndpoint.DatabaseFor("Order", "koan");
        var lower = CouchDbEndpoint.DatabaseFor("order", "koan");
        pascal.Should().NotBe(lower);

        // Non-ASCII Unicode, leading underscore/digit, empty, and >200-char inputs
        var unicode = CouchDbEndpoint.DatabaseFor("café", "koan");
        var unicodeAscii = CouchDbEndpoint.DatabaseFor("cafe", "koan");
        unicode.Should().NotBe(unicodeAscii);

        var leadingUnderscore = CouchDbEndpoint.DatabaseFor("_app", "");
        var leadingDigit = CouchDbEndpoint.DatabaseFor("9app", "");
        var onlyUnderscores = CouchDbEndpoint.DatabaseFor("___", "___");
        var longPrefix = new string('p', 220);
        var longCollectionA = new string('c', 220) + "_a";
        var longCollectionB = new string('c', 220) + "_b";
        var veryLongA = CouchDbEndpoint.DatabaseFor(longCollectionA, longPrefix);
        var veryLongB = CouchDbEndpoint.DatabaseFor(longCollectionB, longPrefix);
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
    public async Task Identity_rejects_null_and_empty_document_ids()
    {
        await using var server = new StubCouchDbServer();
        await using var provider = BuildDataCoreServices(server.BaseUrl).BuildServiceProvider();
        var repo = provider.GetRequiredService<IDataService>().GetRepository<UnitDoc, string>();

        var nullKey = () => repo.Get((string)null!);
        await nullKey.Should().ThrowAsync<ArgumentException>();

        var emptyKey = () => repo.Get(string.Empty);
        await emptyKey.Should().ThrowAsync<ArgumentException>();

        var deleteEmpty = () => repo.Delete(string.Empty);
        await deleteEmpty.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task ReadOnly_DataSourcePlan_refuses_Batch_Save_before_issuing_any_write_HTTP_calls()
    {
        await using var server = new StubCouchDbServer();
        await using var provider = BuildDataCoreServices(server.BaseUrl, extraConfig: new()
        {
            ["Koan:Data:Sources:Default:Access"] = "ReadOnly"
        }).BuildServiceProvider();

        var repo = provider.GetRequiredService<IDataService>().GetRepository<UnitDoc, string>();

        var act = () => repo.CreateBatch()
            .Add(new UnitDoc { Id = "doc-1", Title = "blocked" })
            .Save();

        await act.Should().ThrowAsync<DataSourcePolicyException>();
        server.WriteCallCount.Should().Be(0);
    }

    [Fact]
    public async Task Cross_tenant_ManagedFieldWriteScope_refuses_overwriting_or_deleting_other_tenants_docs_in_Batch_Save()
    {
        var scopeField = ConformanceScope.StorageName("unit_tenant");
        await using var server = new StubCouchDbServer();
        server.Seed("their-write", rev: "1-a", doc: new JsonObject
        {
            ["_id"] = "their-write",
            ["_rev"] = "1-a",
            ["title"] = "tenant-b-owned",
            ["koan"] = new JsonObject { [scopeField] = "tenant-b" }
        });
        server.Seed("their-mutate", rev: "1-b", doc: new JsonObject
        {
            ["_id"] = "their-mutate",
            ["_rev"] = "1-b",
            ["title"] = "tenant-b-owned",
            ["koan"] = new JsonObject { [scopeField] = "tenant-b" }
        });
        server.Seed("their-delete", rev: "1-c", doc: new JsonObject
        {
            ["_id"] = "their-delete",
            ["_rev"] = "1-c",
            ["title"] = "tenant-b-owned",
            ["koan"] = new JsonObject { [scopeField] = "tenant-b" }
        });

        string? currentTenant = null;
        ConformanceScope.Logical("unit_tenant", () => currentTenant, static t => t == typeof(UnitDoc));
        await using var provider = BuildDataCoreServices(server.BaseUrl, useKoanRuntime: true).BuildServiceProvider();
        var repo = provider.GetRequiredService<IDataService>().GetRepository<UnitDoc, string>();

        currentTenant = "tenant-a";
        var overwriteAct = () => repo.CreateBatch()
            .Update(new UnitDoc { Id = "their-write", Title = "hijacked" })
            .Save();
        await overwriteAct.Should().ThrowAsync<CrossScopeWriteException>();

        var mutateAct = () => repo.CreateBatch()
            .Update("their-mutate", doc => doc.Title = "hijacked")
            .Save();
        await mutateAct.Should().ThrowAsync<BatchMutationTargetNotFoundException>();

        var deleteResult = await repo.CreateBatch()
            .Delete("their-delete")
            .Save();
        deleteResult.Deleted.Should().Be(0);

        server.BulkDocsCallCount.Should().Be(0);
        server.PutDocumentCallCount.Should().Be(0);
    }

    [Fact]
    public async Task Missing_delete_ids_return_CompleteItemOutcomes_without_BulkDocs_or_BatchReceiptRejectedException()
    {
        await using var server = new StubCouchDbServer();
        server.Seed("present-1", rev: "1-p", doc: new JsonObject
        {
            ["_id"] = "present-1",
            ["_rev"] = "1-p",
            ["title"] = "keep"
        });

        await using var provider = BuildDataCoreServices(server.BaseUrl).BuildServiceProvider();
        var repo = provider.GetRequiredService<IDataService>().GetRepository<UnitDoc, string>();

        // All-missing delete batch: must return 0 deleted without calling _bulk_docs.
        var allMissing = await repo.CreateBatch()
            .Delete("missing-1")
            .Delete("missing-2")
            .Save();

        allMissing.Deleted.Should().Be(0);
        server.BulkDocsCallCount.Should().Be(0);

        // Mixed missing, existing, and duplicate delete slots.
        var mixed = await repo.CreateBatch()
            .Add(new UnitDoc { Id = "added-1", Title = "one" })
            .Delete("missing-3")
            .Delete("present-1")
            .Delete("present-1")
            .Save();

        mixed.Added.Should().Be(1);
        mixed.Deleted.Should().Be(1);
    }

    [Fact]
    public async Task Missing_mutation_target_throws_BatchMutationTargetNotFoundException_before_writes()
    {
        await using var server = new StubCouchDbServer();
        server.Seed("existing-1", rev: "1-e", doc: new JsonObject
        {
            ["_id"] = "existing-1",
            ["_rev"] = "1-e",
            ["title"] = "before"
        });

        await using var provider = BuildDataCoreServices(server.BaseUrl).BuildServiceProvider();
        var repo = provider.GetRequiredService<IDataService>().GetRepository<UnitDoc, string>();

        var act = () => repo.CreateBatch()
            .Add(new UnitDoc { Id = "add-1", Title = "new" })
            .Update("existing-1", doc => doc.Title = "after")
            .Update("missing-target", doc => doc.Title = "never")
            .Save();

        var ex = (await act.Should().ThrowAsync<BatchMutationTargetNotFoundException>()).Which;
        ex.OperationIndex.Should().Be(1);
        server.BulkDocsCallCount.Should().Be(0);
        server.PutDocumentCallCount.Should().Be(0);
    }

    [Fact]
    public async Task BulkPut_reuses_all_docs_payload_without_N_plus_1_or_duplicate_key_crash()
    {
        var scopeField = ConformanceScope.StorageName("unit_tenant");
        await using var server = new StubCouchDbServer();
        server.Seed("dup-1", rev: "1-d", doc: new JsonObject
        {
            ["_id"] = "dup-1",
            ["_rev"] = "1-d",
            ["title"] = "initial",
            ["koan"] = new JsonObject { [scopeField] = "tenant-a" }
        });

        string? currentTenant = null;
        ConformanceScope.Logical("unit_tenant", () => currentTenant, static t => t == typeof(UnitDoc));
        await using var provider = BuildDataCoreServices(server.BaseUrl, useKoanRuntime: true).BuildServiceProvider();
        var repo = provider.GetRequiredService<IDataService>().GetRepository<UnitDoc, string>();

        currentTenant = "tenant-b";
        var scopedAct = () => repo.UpsertMany([new UnitDoc { Id = "dup-1", Title = "hijack" }]);
        await scopedAct.Should().ThrowAsync<CrossScopeWriteException>();
        server.SingleGetCount.Should().Be(0);
        server.BulkDocsCallCount.Should().Be(0);

        currentTenant = "tenant-a";
        var count = await repo.UpsertMany(
        [
            new UnitDoc { Id = "dup-1", Title = "first" },
            new UnitDoc { Id = "dup-1", Title = "second" }
        ]);
        count.Should().Be(2);

        server.SingleGetCount.Should().Be(0);
        server.BulkDocsCallCount.Should().Be(1);
    }

    private static ServiceCollection BuildDataCoreServices(
        string baseUrl,
        Dictionary<string, string?>? extraConfig = null,
        bool useKoanRuntime = false)
    {
        var values = new Dictionary<string, string?>
        {
            ["Koan:Data:Sources:Default:Adapter"] = "couchdb",
            ["Koan:Data:Sources:Default:ConnectionString"] = baseUrl,
            ["Koan:Data:CouchDb:Database"] = "koan",
            ["Koan:BackgroundServices:Enabled"] = "false"
        };
        if (extraConfig is not null)
        {
            foreach (var kv in extraConfig)
                values[kv.Key] = kv.Value;
        }

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        if (useKoanRuntime)
            services.AddKoan();
        else
            services.AddKoanDataCore();
        return services;
    }

    private sealed class StubCouchDbServer : IAsyncDisposable
    {
        private readonly HttpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loop;
        private readonly ConcurrentDictionary<string, JsonObject> _docs = new(StringComparer.Ordinal);
        private int _revSequence = 1;
        private int _bulkDocsCalls;
        private int _singleGetCalls;
        private int _putDocCalls;
        private int _writeCalls;

        public string BaseUrl { get; }
        public int BulkDocsCallCount => Volatile.Read(ref _bulkDocsCalls);
        public int SingleGetCount => Volatile.Read(ref _singleGetCalls);
        public int PutDocumentCallCount => Volatile.Read(ref _putDocCalls);
        public int WriteCallCount => Volatile.Read(ref _writeCalls);

        public StubCouchDbServer()
        {
            var port = ReservePort();
            BaseUrl = $"http://127.0.0.1:{port}";
            _listener = new HttpListener();
            _listener.Prefixes.Add(BaseUrl + "/");
            _listener.Start();
            _loop = ServeLoop(_cts.Token);
        }

        public void Seed(string id, string rev, JsonObject doc)
        {
            var clone = (JsonObject)doc.DeepClone();
            clone["_id"] = id;
            clone["_rev"] = rev;
            _docs[id] = clone;
        }

        private async Task ServeLoop(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                HttpListenerContext context;
                try { context = await _listener.GetContextAsync().WaitAsync(ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
                catch (HttpListenerException) { break; }
                catch (ObjectDisposedException) { break; }

                await Handle(context, ct).ConfigureAwait(false);
            }
        }

        private async Task Handle(HttpListenerContext context, CancellationToken ct)
        {
            var method = context.Request.HttpMethod;
            var path = context.Request.Url?.AbsolutePath ?? string.Empty;

            if (method == "GET" && path == "/_up")
            {
                await WriteJson(context.Response, 200, new JsonObject { ["status"] = "ok" }, ct).ConfigureAwait(false);
                return;
            }

            if (method == "HEAD" && path.Count(static c => c == '/') == 1)
            {
                context.Response.StatusCode = 200;
                context.Response.Close();
                return;
            }

            if (method == "PUT" && path.Count(static c => c == '/') == 1)
            {
                await WriteJson(context.Response, 201, new JsonObject { ["ok"] = true }, ct).ConfigureAwait(false);
                return;
            }

            if (method == "GET" && path.Count(static c => c == '/') >= 2 && !path.EndsWith("/_all_docs", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _singleGetCalls);
                var id = Uri.UnescapeDataString(path[(path.LastIndexOf('/') + 1)..]);
                if (_docs.TryGetValue(id, out var found))
                    await WriteJson(context.Response, 200, (JsonObject)found.DeepClone(), ct).ConfigureAwait(false);
                else
                    await WriteJson(context.Response, 404, new JsonObject { ["error"] = "not_found", ["reason"] = "missing" }, ct).ConfigureAwait(false);
                return;
            }

            if (method == "PUT" && path.Count(static c => c == '/') >= 2)
            {
                Interlocked.Increment(ref _putDocCalls);
                Interlocked.Increment(ref _writeCalls);
                var id = Uri.UnescapeDataString(path[(path.LastIndexOf('/') + 1)..]);
                var body = await ReadBodyJson(context.Request, ct).ConfigureAwait(false);
                var nextRev = $"{Interlocked.Increment(ref _revSequence)}-stub";
                var stored = (JsonObject)(body?.DeepClone() ?? new JsonObject());
                stored["_id"] = id;
                stored["_rev"] = nextRev;
                _docs[id] = stored;
                await WriteJson(context.Response, 201, new JsonObject { ["ok"] = true, ["id"] = id, ["rev"] = nextRev }, ct).ConfigureAwait(false);
                return;
            }

            if (method == "DELETE" && path.Count(static c => c == '/') >= 2)
            {
                Interlocked.Increment(ref _writeCalls);
                var id = Uri.UnescapeDataString(path[(path.LastIndexOf('/') + 1)..]);
                if (_docs.TryRemove(id, out _))
                    await WriteJson(context.Response, 200, new JsonObject { ["ok"] = true, ["id"] = id }, ct).ConfigureAwait(false);
                else
                    await WriteJson(context.Response, 404, new JsonObject { ["error"] = "not_found" }, ct).ConfigureAwait(false);
                return;
            }

            if (method == "POST" && path.EndsWith("/_all_docs", StringComparison.Ordinal))
            {
                var body = await ReadBodyJson(context.Request, ct).ConfigureAwait(false);
                var keys = body?["keys"]?.AsArray().Select(static k => k!.GetValue<string>()).ToArray() ?? [];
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
                        rows.Add(new JsonObject { ["key"] = key, ["error"] = "not_found" });
                    }
                }
                await WriteJson(context.Response, 200, new JsonObject { ["rows"] = rows }, ct).ConfigureAwait(false);
                return;
            }

            if (method == "POST" && path.EndsWith("/_bulk_docs", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _bulkDocsCalls);
                Interlocked.Increment(ref _writeCalls);
                var body = await ReadBodyJson(context.Request, ct).ConfigureAwait(false);
                var docs = body?["docs"]?.AsArray().OfType<JsonObject>().ToArray() ?? [];
                var results = new JsonArray();
                foreach (var doc in docs)
                {
                    var id = doc["_id"]!.GetValue<string>();
                    var deleted = doc.TryGetPropertyValue("_deleted", out var delNode) && delNode is JsonValue delVal && delVal.TryGetValue<bool>(out var isDel) && isDel;
                    var nextRev = $"{Interlocked.Increment(ref _revSequence)}-stub";
                    if (deleted)
                    {
                        _docs.TryRemove(id, out _);
                    }
                    else
                    {
                        var stored = (JsonObject)doc.DeepClone();
                        stored["_rev"] = nextRev;
                        _docs[id] = stored;
                    }
                    results.Add(new JsonObject { ["ok"] = true, ["id"] = id, ["rev"] = nextRev });
                }
                await WriteJson(context.Response, 201, results, ct).ConfigureAwait(false);
                return;
            }

            await WriteJson(context.Response, 404, new JsonObject { ["error"] = "not_found" }, ct).ConfigureAwait(false);
        }

        private static async Task<JsonObject?> ReadBodyJson(HttpListenerRequest request, CancellationToken ct)
        {
            using var reader = new StreamReader(request.InputStream, request.ContentEncoding ?? Encoding.UTF8);
            var text = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text) as JsonObject;
        }

        private static async Task WriteJson(HttpListenerResponse response, int status, JsonNode payload, CancellationToken ct)
        {
            var bytes = Encoding.UTF8.GetBytes(payload.ToJsonString());
            response.StatusCode = status;
            response.ContentType = "application/json";
            response.ContentLength64 = bytes.Length;
            await response.OutputStream.WriteAsync(bytes, ct).ConfigureAwait(false);
            response.Close();
        }

        private static int ReservePort()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            try { _listener.Stop(); _listener.Close(); } catch { }
            try { await _loop.ConfigureAwait(false); } catch { }
            _cts.Dispose();
        }
    }
}
