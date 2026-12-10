using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.Cache.Abstractions.Primitives;
using Koan.Cache.Abstractions.Stores;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Testing.Integration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Koan.Testing.Shared;

namespace Koan.Cache.Adapter.Sqlite.Tests.Specs;

/// <summary>
/// <c>FailureClassification</c> on the SQLite store (core layer 5.8): each SQLite result code it can meet has one
/// meaning, and a file it cannot use never fails a cache call: the store's node fails, the <c>cache</c> node is
/// degraded, reads miss and writes are dropped.
/// </summary>
public sealed class SqliteCacheFailureSpec : IDisposable
{
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"koan-cache-failure-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        KoanTestFolder.DeleteDatabase(_databasePath);
    }

    [Theory]
    [InlineData(1, AdapterFailureKind.InvalidResponse)]
    [InlineData(5, AdapterFailureKind.Transient)]
    [InlineData(6, AdapterFailureKind.Transient)]
    [InlineData(8, AdapterFailureKind.Forbidden)]
    [InlineData(10, AdapterFailureKind.Unreachable)]
    [InlineData(13, AdapterFailureKind.Overloaded)]
    [InlineData(14, AdapterFailureKind.Unreachable)]
    [InlineData(26, AdapterFailureKind.InvalidResponse)]
    [InlineData(19, AdapterFailureKind.Unknown)]
    public async Task Each_sqlite_result_code_has_one_meaning(int code, AdapterFailureKind kind)
    {
        await using var node = await Build(TestContext.Current.CancellationToken);
        Store(node).Failures.Classify(new SqliteException("sqlite failed", code), out _).Kind.Should().Be(kind);
    }

    [Fact]
    public async Task A_file_that_is_not_a_database_degrades_the_cache_and_fails_no_call()
    {
        var ct = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(_databasePath, "this is not a sqlite database, it is a sentence", ct);
        await using var node = await Build(ct);
        var client = node.Services.GetRequiredService<ICacheClient>();
        var entry = client.CreateEntry<string>(new CacheKey("unusable")).WithAbsoluteTtl(TimeSpan.FromMinutes(5));

        await entry.Set("value", ct);
        (await entry.Get(ct)).Should().BeNull("a store that cannot be used is a miss, not a failure");

        var cache = node.Services.GetRequiredService<AdapterGraph>().Node("cache");
        cache.Status.State.Should().Be(NodeState.Degraded);
        cache.Status.Message.Should().Contain("sqlite");
        node.Services.GetRequiredService<AdapterGraph>().IsReady.Should().BeTrue();
    }

    private static ICacheStore Store(IntegrationHost node)
        => node.Services.GetServices<ICacheStore>().Single(store => store.Name == "sqlite");

    private Task<IntegrationHost> Build(CancellationToken ct)
        => KoanIntegrationHost.Configure()
            .WithSetting("Koan:Cache:Adapters:Sqlite:DatabasePath", _databasePath)
            .ConfigureServices(services =>
            {
                services.AddLogging();
                services.AddKoan();
            })
            .Start(ct);
}
