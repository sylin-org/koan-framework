using System.Net;
using System.Text.Json;
using AwesomeAssertions;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Data.Abstractions;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Decorators;
using Koan.Data.Core.Pipeline;
using Koan.Data.Core.Stores;
using Koan.Web.Attributes;
using Koan.Web.Authorization;
using Koan.Web.Controllers;
using Koan.Web.Extensions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Koan.Web.WellKnown.Tests;

public sealed class PaginationCountExecutionSpec
{
    [Fact]
    public async Task IncludeCount_controls_count_execution_and_total_dependent_headers()
    {
        using var host = await Start();
        AppHost.Bind(host.Services);
        await PaginationCountProbeEntity.RemoveAll();
        for (var i = 0; i < 25; i++)
            await new PaginationCountProbeEntity { Id = $"row-{i:D2}" }.Save();

        PaginationCountProbe.Reset();
        var client = host.GetTestClient();
        var withoutCount = await client.GetAsync("/pagination-without-count?page=1&pageSize=20");

        withoutCount.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ReadCount(withoutCount)).Should().Be(20);
        withoutCount.Headers.GetValues("X-Page").Should().ContainSingle().Which.Should().Be("1");
        withoutCount.Headers.GetValues("X-Page-Size").Should().ContainSingle().Which.Should().Be("20");
        withoutCount.Headers.Contains("X-Total-Count").Should().BeFalse();
        withoutCount.Headers.Contains("X-Total-Pages").Should().BeFalse();
        withoutCount.Headers.Contains("Link").Should().BeFalse();
        PaginationCountProbe.TotalRequests.Should().Be(0);
        PaginationCountProbe.StoreReads.Should().Be(1);

        PaginationCountProbe.Reset();
        var withCount = await client.GetAsync("/pagination-with-count?page=1&pageSize=20");

        withCount.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ReadCount(withCount)).Should().Be(20);
        withCount.Headers.GetValues("X-Total-Count").Should().ContainSingle().Which.Should().Be("25");
        withCount.Headers.GetValues("X-Total-Pages").Should().ContainSingle().Which.Should().Be("2");
        // The in-memory store does not judge a window, so the read executor takes the page from the candidates it read whole
        // and the total is the count of that one read (READ-WINDOW): count work rides the read, not a second store request.
        PaginationCountProbe.TotalRequests.Should().Be(0);
        PaginationCountProbe.StoreReads.Should().Be(1);

        PaginationCountProbe.Reset();
        var withoutPagination = await client.GetAsync("/pagination-off");

        withoutPagination.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        PaginationCountProbe.TotalRequests.Should().Be(0);

        await host.StopAsync();
    }

    private static async Task<int> ReadCount(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetArrayLength();
    }

    private static async Task<IHost> Start()
    {
        var host = Host.CreateDefaultBuilder().ConfigureWebHost(web =>
        {
            web.UseTestServer();
            web.UseEnvironment("Test");
            web.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Koan:Environment"] = "Test",
                    ["Koan:Data:Sources:Default:Adapter"] = "inmemory",
                    ["Koan:Data:Sources:Default:ConnectionString"] = "memory://pagination-count-execution",
                    ["Koan:Web:Pagination:MaxPageSize"] = "20",
                    ["Koan:Web:Pagination:AbsoluteMaxRecords"] = "20",
                    ["Koan:BackgroundServices:Enabled"] = "false",
                    ["Logging:LogLevel:Default"] = "Warning"
                }));
            web.ConfigureServices(services =>
            {
                services.AddKoan();
                services.AddSingleton<IStorePathDecorator, PaginationCountObserver>();
                services.AddKoanControllersFrom<PaginationWithoutCountController>();
            });
            web.Configure(_ => { });
        }).Build();
        await host.StartAsync(TestContext.Current.CancellationToken);
        return host;
    }
}

[Access(read: Access.Anyone)]
public sealed class PaginationCountProbeEntity : Entity;

[Route("pagination-without-count")]
[Pagination(Mode = PaginationMode.Required, DefaultSize = 20, MaxSize = 20, IncludeCount = false)]
public sealed class PaginationWithoutCountController : EntityController<PaginationCountProbeEntity>;

[Route("pagination-with-count")]
[Pagination(Mode = PaginationMode.Required, DefaultSize = 20, MaxSize = 20)]
public sealed class PaginationWithCountController : EntityController<PaginationCountProbeEntity>;

[Route("pagination-off")]
[Pagination(Mode = PaginationMode.Off)]
public sealed class PaginationOffController : EntityController<PaginationCountProbeEntity>;

internal static class PaginationCountProbe
{
    private static int _totalRequests;
    private static int _storeReads;

    public static int TotalRequests => Volatile.Read(ref _totalRequests);

    public static int StoreReads => Volatile.Read(ref _storeReads);

    public static void RecordRead() => Interlocked.Increment(ref _storeReads);

    public static void Record() => Interlocked.Increment(ref _totalRequests);

    public static void Reset() { Interlocked.Exchange(ref _totalRequests, 0); Interlocked.Exchange(ref _storeReads, 0); }
}

internal sealed class PaginationCountObserver : IStorePathDecorator
{
    public IStorePath<TEntity, TKey>? TryDecorate<TEntity, TKey>(
        IStorePath<TEntity, TKey> path, DataRepositoryDecorationContext context, IServiceProvider services)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
        => typeof(TEntity) == typeof(PaginationCountProbeEntity) ? new CountingPath<TEntity, TKey>(path) : null;

    private sealed class CountingPath<TEntity, TKey>(IStorePath<TEntity, TKey> inner)
        : DelegatingStorePath<TEntity, TKey>(inner)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        public override Task<RepositoryQueryResult<TEntity>> Query(
            DataOperationContext operation, QueryDefinition query, CancellationToken ct)
        {
            PaginationCountProbe.RecordRead();
            if (query.CountStrategy is not null) PaginationCountProbe.Record();
            return Inner.Query(operation, query, ct);
        }

        public override Task<CountResult> Count(DataOperationContext operation, QueryDefinition query, CancellationToken ct)
        {
            PaginationCountProbe.Record();
            return Inner.Count(operation, query, ct);
        }

        public override Task<BoundedQueryResult<TEntity>> QueryBoundedCandidates(
            DataOperationContext operation, QueryDefinition query, int maxCandidates, CancellationToken ct)
        {
            if (query.CountStrategy is not null) PaginationCountProbe.Record();
            return Inner.QueryBoundedCandidates(operation, query, maxCandidates, ct);
        }
    }
}
