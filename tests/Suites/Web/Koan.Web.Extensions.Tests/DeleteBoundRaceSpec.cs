using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.Core.Capabilities;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core.Decorators;
using Koan.Data.Core.Pipeline;
using Koan.Data.Core.Stores;
using Koan.Data.Core.Model;
using Koan.Web.Authorization;
using Koan.Web.Extensions;
using Xunit;

namespace Koan.Web.Extensions.Tests;

/// <summary>
/// NK-293 / DATA-0156: the delete bound is checked on the loaded row, and a row can change owner before the delete
/// runs. A decorator inside the Data facade reassigns the row to another owner right after the endpoint's bound check
/// reads it. The delete must then remove nothing and answer 404, by id and by id list.
/// </summary>
[Collection(RestEntityCollection.Name)]
public sealed class DeleteBoundRaceSpec(RestEntityWebFactory fx)
{
    [Fact]
    public async Task Delete_by_id_of_a_row_that_changed_owner_after_the_check_is_404()
    {
        const string alice = "race-del-alice", bob = "race-del-bob";
        var id = await Create(alice, "single");

        DossierRace.Arm(id, bob);
        (await Send(HttpMethod.Delete, $"/api/dossier/{id}", alice)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        DossierRace.Fired.Should().BeTrue("the owner change must land between the check and the delete");
        (await Send(HttpMethod.Get, $"/api/dossier/{id}", bob)).StatusCode.Should().Be(HttpStatusCode.OK, "bob's row survives");
    }

    [Fact]
    public async Task Delete_many_skips_a_row_that_changed_owner_after_the_check()
    {
        const string alice = "race-bulk-alice", bob = "race-bulk-bob";
        var id = await Create(alice, "bulk");

        DossierRace.Arm(id, bob);
        var res = await Send(HttpMethod.Delete, "/api/dossier/bulk", alice, $"[\"{id}\"]");
        res.IsSuccessStatusCode.Should().BeTrue();
        JsonNode.Parse(await res.Content.ReadAsStringAsync())!["deleted"]!.GetValue<int>().Should().Be(0);
        DossierRace.Fired.Should().BeTrue("the owner change must land between the check and the delete");
        (await Send(HttpMethod.Get, $"/api/dossier/{id}", bob)).StatusCode.Should().Be(HttpStatusCode.OK, "bob's row survives");
    }

    private async Task<string> Create(string user, string text)
    {
        var res = await Send(HttpMethod.Post, "/api/dossier", user, $"{{\"text\":\"{text}\"}}");
        res.IsSuccessStatusCode.Should().BeTrue($"create for {user} should succeed");
        var o = JsonNode.Parse(await res.Content.ReadAsStringAsync())!.AsObject();
        return (o["id"] ?? o["Id"])!.GetValue<string>();
    }

    private Task<HttpResponseMessage> Send(HttpMethod method, string path, string user, string? json = null)
    {
        var req = new HttpRequestMessage(method, path);
        req.Headers.Add("X-Test-User", user);
        if (json is not null) req.Content = new StringContent(json, Encoding.UTF8, "application/json");
        return fx.Client.SendAsync(req);
    }
}

/// <summary>An owned entity whose delete bound is its Read constraint (SEC-0013).</summary>
[RestEntity]
[StorageName("rest_dossiers")]
public sealed class Dossier : Entity
{
    public string? OwnerId { get; set; }
    public string Text { get; set; } = "";
}

public sealed class DossierAccess : EntityAccess<Dossier>
{
    protected override Expression<Func<Dossier, bool>>? Owner => d => d.OwnerId == CurrentUserId;

    public override IAccessFilter<Dossier> Constrain(IAccessFilter<Dossier> q, AccessAction action) => action switch
    {
        AccessAction.Create => q.Stamp(d => d.OwnerId, CurrentUserId),
        AccessAction.Read => q.Where(Owner!),
        _ => q,
    };
}

/// <summary>Reassigns one armed row to another owner as soon as a read returns it, once.</summary>
internal sealed class DossierRace : IStorePathDecorator
{
    private static volatile string? _id;
    private static volatile string? _owner;
    private static volatile bool _fired;

    public static bool Fired => _fired;

    public static void Arm(string id, string owner)
    {
        _fired = false;
        _owner = owner;
        _id = id;
    }

    public IStorePath<TEntity, TKey>? TryDecorate<TEntity, TKey>(
        IStorePath<TEntity, TKey> path, DataRepositoryDecorationContext context, IServiceProvider services)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
        => typeof(TEntity) == typeof(Dossier) && typeof(TKey) == typeof(string)
            ? (IStorePath<TEntity, TKey>)(object)new RacingPath((IStorePath<Dossier, string>)(object)path)
            : null;

    private static async Task AfterRead(
        IStorePath<Dossier, string> inner, DataOperationContext operation, IEnumerable<Dossier?> rows, CancellationToken ct)
    {
        if (_id is not { } id || _owner is not { } owner || !rows.Any(row => row?.Id == id)) return;
        _id = null;
        var row = (await inner.Get(operation, id, ct))!;
        row.OwnerId = owner;
        await inner.Upsert(operation, StoreCall.None, row, ct);
        _fired = true;
    }

    private sealed class RacingPath(IStorePath<Dossier, string> inner) : DelegatingStorePath<Dossier, string>(inner)
    {
        public override async Task<Dossier?> Get(DataOperationContext operation, string id, CancellationToken ct)
        {
            var row = await Inner.Get(operation, id, ct);
            await AfterRead(Inner, operation, [row], ct);
            return row;
        }

        public override async Task<IReadOnlyList<Dossier?>> GetMany(
            DataOperationContext operation, IEnumerable<string> ids, CancellationToken ct)
        {
            var rows = await Inner.GetMany(operation, ids, ct);
            await AfterRead(Inner, operation, rows, ct);
            return rows;
        }

        public override async Task<RepositoryQueryResult<Dossier>> Query(
            DataOperationContext operation, QueryDefinition query, CancellationToken ct)
        {
            var result = await Inner.Query(operation, query, ct);
            await AfterRead(Inner, operation, result.Items, ct);
            return result;
        }
    }
}
