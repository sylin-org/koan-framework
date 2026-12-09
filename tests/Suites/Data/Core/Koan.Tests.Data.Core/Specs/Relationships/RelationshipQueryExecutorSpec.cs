using AwesomeAssertions;
using Koan.Core.Diagnostics;
using Koan.Core.Hosting.App;
using Koan.Data.Abstractions;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Relationships;
using Koan.Tests.Data.Core.Support;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Data.Core.Specs.Relationships;

public sealed class RelationshipQueryExecutorSpec : IAsyncLifetime
{
    private readonly IDisposable _hostFlow = AppHost.OpenFlow();
    private DataCoreRuntimeFixture _fixture = null!;

    public async ValueTask InitializeAsync()
        => _fixture = await DataCoreRuntimeFixture.Create(includeSqlite: true);

    public async ValueTask DisposeAsync()
        => await _fixture.DisposeAsync();

    [Fact]
    public async Task InMemory_child_read_returns_the_matching_rows_and_the_read_plan_records_where_it_was_judged()
    {
        _fixture.BindHost();
        var parent = new MemoryParent { Name = "parent" };
        await parent.Save();
        await new MemoryChild { ParentId = parent.Id, Name = "included" }.Save();
        await new MemoryChild { ParentId = Guid.CreateVersion7().ToString(), Name = "other" }.Save();

        var result = await Executor.LoadChildren<MemoryParent, MemoryChild, string>(
            [parent.Id], nameof(MemoryChild.ParentId));

        result.Decision.ResultCount.Should().Be(1);
        result.ByParent[parent.Id].Select(child => child.Name).Should().Equal("included");
        Facts.Current.Facts.Should().Contain(fact =>
            fact.Code == Koan.Data.Core.Infrastructure.Constants.Diagnostics.Codes.ReadPlan
            && fact.Subject.Contains(nameof(MemoryChild)));
    }

    [Fact]
    public async Task Sqlite_child_read_returns_the_matching_rows()
    {
        _fixture.BindHost();
        var parent = new SqliteParent();
        await parent.Save();
        await new SqliteChild { ParentId = parent.Id, Name = "native" }.Save();

        var result = await Executor.LoadChildren<SqliteParent, SqliteChild, string>(
            [parent.Id], nameof(SqliteChild.ParentId));

        result.ByParent[parent.Id].Should().ContainSingle().Which.Name.Should().Be("native");
    }

    [Fact]
    public async Task Entity_first_child_surface_uses_the_same_negotiation_policy()
    {
        _fixture.BindHost();
        var memoryParent = new MemoryParent();
        await memoryParent.Save();
        await new MemoryChild { ParentId = memoryParent.Id, Name = "entity-first" }.Save();

        var memoryChildren = await memoryParent.GetChildren<MemoryChild>();
        memoryChildren.Should().ContainSingle().Which.Name.Should().Be("entity-first");

        var jsonParent = new JsonParent();
        await jsonParent.Save();
        await new JsonChild { ParentId = jsonParent.Id, Name = "explicit" }.Save();

        var jsonChildren = await jsonParent.GetChildren<JsonChild>(RelationshipQueryPolicy.Bounded(10));
        jsonChildren.Should().ContainSingle().Which.Name.Should().Be("explicit");
    }

    [Fact]
    public async Task Json_reads_a_scan_under_an_explicit_candidate_bound()
    {
        _fixture.BindHost();
        var parent = new JsonParent();
        await parent.Save();
        await new JsonChild { ParentId = parent.Id, Name = "bounded" }.Save();

        var result = await Executor.LoadChildren<JsonParent, JsonChild, string>(
            [parent.Id],
            nameof(JsonChild.ParentId),
            policy: RelationshipQueryPolicy.Bounded(10));

        result.Decision.CandidateLimit.Should().Be(10);
        result.ByParent[parent.Id].Should().ContainSingle().Which.Name.Should().Be("bounded");
    }

    [Fact]
    public async Task Candidate_bound_refuses_partial_results_and_cancellation_is_honored()
    {
        _fixture.BindHost();
        var parent = new LimitedJsonParent();
        await parent.Save();
        await new LimitedJsonChild { ParentId = parent.Id }.Save();
        await new LimitedJsonChild { ParentId = parent.Id }.Save();
        await new LimitedJsonChild { ParentId = parent.Id }.Save();

        var rejected = await Assert.ThrowsAsync<RelationshipQueryRejectedException>(() =>
            Executor.LoadChildren<LimitedJsonParent, LimitedJsonChild, string>(
                [parent.Id],
                nameof(LimitedJsonChild.ParentId),
                policy: RelationshipQueryPolicy.Bounded(2)));
        rejected.ReasonCode.Should().Be(Koan.Data.Core.Infrastructure.Constants.Diagnostics.Reasons.FallbackLimit);
        rejected.IsLimitExceeded.Should().BeTrue();

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Executor.LoadChildren<LimitedJsonParent, LimitedJsonChild, string>(
                [parent.Id],
                nameof(LimitedJsonChild.ParentId),
                policy: RelationshipQueryPolicy.Bounded(10),
                ct: cancelled.Token));
    }

    [Fact]
    public async Task Candidate_limit_bounds_the_examination_so_a_store_answering_whole_is_bounded_by_the_rows_it_returns()
    {
        _fixture.BindHost();
        var parent = new SqliteParent();
        await parent.Save();
        for (var i = 0; i < 5; i++)
            await new SqliteChild { ParentId = parent.Id, Name = $"native-{i}" }.Save();

        // R-RW5-a: the cap is the candidate limit, else the result limit; a store that places the whole filter examines the
        // rows it returns, so five rows cross a candidate limit of two whatever the result limit.
        var refused = await Assert.ThrowsAsync<RelationshipQueryRejectedException>(() =>
            Executor.LoadChildren<SqliteParent, SqliteChild, string>(
                [parent.Id],
                nameof(SqliteChild.ParentId),
                policy: RelationshipQueryPolicy.Bounded(2, 100)));
        refused.ReasonCode.Should().Be(Koan.Data.Core.Infrastructure.Constants.Diagnostics.Reasons.FallbackLimit);

        var within = await Executor.LoadChildren<SqliteParent, SqliteChild, string>(
            [parent.Id],
            nameof(SqliteChild.ParentId),
            policy: RelationshipQueryPolicy.Bounded(5, 100));
        within.ByParent[parent.Id].Should().HaveCount(5);
    }

    [Fact]
    public async Task Strict_policy_reads_a_scan_store_and_records_where_the_read_was_judged()
    {
        _fixture.BindHost();
        var parent = new JsonParent();
        await parent.Save();
        await new JsonChild { ParentId = parent.Id, Name = "scan" }.Save();

        var result = await Executor.LoadChildren<JsonParent, JsonChild, string>(
            [parent.Id], nameof(JsonChild.ParentId), policy: RelationshipQueryPolicy.Strict);

        result.ByParent[parent.Id].Should().ContainSingle().Which.Name.Should().Be("scan");
        Facts.Current.Facts.Should().Contain(fact =>
            fact.Code == Koan.Data.Core.Infrastructure.Constants.Diagnostics.Codes.ReadPlan
            && fact.Subject.Contains(nameof(JsonChild)));
    }

    private IRelationshipQueryExecutor Executor
        => _fixture.Services.GetRequiredService<IRelationshipQueryExecutor>();

    private IKoanRuntimeFacts Facts
        => _fixture.Services.GetRequiredService<IKoanRuntimeFacts>();

    [DataAdapter("inmemory")]
    private sealed class MemoryParent : Entity { public string? Name { get; set; } }

    [DataAdapter("inmemory")]
    private sealed class MemoryChild : Entity
    {
        [Parent(typeof(MemoryParent))]
        public string ParentId { get; set; } = "";
        public string? Name { get; set; }
    }

    [DataAdapter("sqlite")]
    private sealed class SqliteParent : Entity;

    [DataAdapter("sqlite")]
    private sealed class SqliteChild : Entity
    {
        [Parent(typeof(SqliteParent))]
        public string ParentId { get; set; } = "";
        public string? Name { get; set; }
    }

    [DataAdapter("json")]
    private sealed class JsonParent : Entity;

    [DataAdapter("json")]
    private sealed class JsonChild : Entity
    {
        [Parent(typeof(JsonParent))]
        public string ParentId { get; set; } = "";
        public string? Name { get; set; }
    }

    [DataAdapter("json")]
    private sealed class LimitedJsonParent : Entity;

    [DataAdapter("json")]
    private sealed class LimitedJsonChild : Entity
    {
        [Parent(typeof(LimitedJsonParent))]
        public string ParentId { get; set; } = "";
    }
}
