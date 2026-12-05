using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.Core.Capabilities;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Pipeline;
using Koan.Testing.Containers;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Data.Connector.Mongo.Tests.Specs;

/// <summary>
/// DATA-0106 §2 — the read-filter contributor seam proven <b>adapter-agnostic</b> on MongoDB (a different store
/// family: native BSON document filters). The identical fake moderation axis used on
/// SQLite rides Mongo unchanged: the row's own <c>ModStatus</c> + an <see cref="IReadFilterContributor"/> whose
/// <b>non-equality</b> predicate (<c>ModStatus $ne "hidden"</c>) folds — through the SAME <c>FieldPathResolver</c>, no Mongo-specific
/// read branch — into Query/Count, the get-by-id / delete-by-id IDOR lowering, and the mass-delete paths. This is the
/// "would Moderation hit a wall on a non-relational adapter?" proof: it does not. The fail-closed/pushability checks
/// (§4) are adapter-agnostic facade logic proven on SQLite; Mongo pushes <c>$ne</c>, so the happy path is identical.
/// Real <c>AddKoan()</c> boot against a Testcontainers Mongo (ARCH-0079).
/// </summary>
public sealed class MongoReadFilterContributorSpec(MongoFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<MongoFixture>(fixture, output), IDisposable
{
    private static readonly AsyncLocal<bool> _moderator = new();

    public void Dispose()
    {
        _moderator.Value = false;
    }

    private static IDisposable AsModerator()
    {
        var prev = _moderator.Value;
        _moderator.Value = true;
        return new Pop(() => _moderator.Value = prev);
    }

    private sealed class Pop(Action undo) : IDisposable { public void Dispose() => undo(); }

    public sealed class Doc : Entity
    {
        public string Title { get; set; } = "";
        public string ModStatus { get; set; } = "";   // the row's own moderation status
    }

    private sealed class ModerationReadContributor : IReadFilterContributor
    {
        public Filter? ReadFilter(Koan.Data.Core.Pipeline.ReadScopeInput input)
        {
            if (input.Entity.EntityType != typeof(Doc)) return null;
            if (_moderator.Value) return null;
            return Filter.On(FieldPath.Of("ModStatus"), FilterOperator.Ne, FilterValue.Of("hidden"));
        }
        public DataIsolationRequirement RequiredIsolation => DataIsolationRequirement.RowScoped;
        public bool ExcludesFromCache(Type entityType) => entityType == typeof(Doc);
    }

    [Fact(DisplayName = "Mongo: a non-equality read-filter contributor scopes Query/Count and adds no auto-equality for the moderator")]
    public async Task Non_equality_predicate_scopes_query_and_count()
    {
        RequireBackingStore();
        await using var host = await Boot(
            services => services.AddSingleton<IReadFilterContributor, ModerationReadContributor>());
        using var _ = Lease(NewPartition());

        Doc visible, hidden;
        visible = await new Doc { Title = "v", ModStatus = "visible" }.Save();
        hidden = await new Doc { Title = "h", ModStatus = "hidden" }.Save();

        (await Doc.All()).Select(d => d.Id).Should().Equal(visible.Id);
        using (AsModerator()) (await Doc.All()).Select(d => d.Id).Should().BeEquivalentTo(new[] { visible.Id, hidden.Id });

        (await Data<Doc, string>.Count(QueryDefinition.All)).Should().Be(1);
        using (AsModerator()) (await Data<Doc, string>.Count(QueryDefinition.All)).Should().Be(2);
    }

    [Fact(DisplayName = "Mongo: a non-equality read-filter contributor IDOR-protects get-by-id and delete-by-id")]
    public async Task Non_equality_predicate_protects_key_operations()
    {
        RequireBackingStore();
        await using var host = await Boot(
            services => services.AddSingleton<IReadFilterContributor, ModerationReadContributor>());
        using var _ = Lease(NewPartition());

        Doc visible, hidden;
        visible = await new Doc { Title = "v", ModStatus = "visible" }.Save();
        hidden = await new Doc { Title = "h", ModStatus = "hidden" }.Save();

        (await Doc.Get(hidden.Id)).Should().BeNull();
        (await Doc.Get(visible.Id)).Should().NotBeNull();
        (await Doc.Get(new[] { visible.Id, hidden.Id })).Where(d => d is not null).Select(d => d!.Id).Should().Equal(visible.Id);
        using (AsModerator()) (await Doc.Get(hidden.Id)).Should().NotBeNull();

        (await Doc.Remove(hidden.Id)).Should().BeFalse();
        using (AsModerator()) (await Doc.Get(hidden.Id)).Should().NotBeNull();
    }

    [Fact(DisplayName = "Mongo: a non-equality read-filter contributor scopes the mass-delete paths (DeleteMany/DeleteAll/RemoveAll)")]
    public async Task Non_equality_predicate_scopes_mass_deletes()
    {
        RequireBackingStore();
        await using var host = await Boot(
            services => services.AddSingleton<IReadFilterContributor, ModerationReadContributor>());
        using var _ = Lease(NewPartition());

        Doc visible, hidden;
        visible = await new Doc { Title = "v", ModStatus = "visible" }.Save();
        hidden = await new Doc { Title = "h", ModStatus = "hidden" }.Save();

        (await Doc.Remove(new[] { visible.Id, hidden.Id })).Should().Be(1);
        using (AsModerator()) (await Doc.Get(hidden.Id)).Should().NotBeNull();

        await new Doc { Title = "v2", ModStatus = "visible" }.Save();
        await Data<Doc, string>.DeleteAll();
        using (AsModerator()) (await Doc.All()).Select(d => d.Id).Should().Equal(hidden.Id);

        await new Doc { Title = "v3", ModStatus = "visible" }.Save();
        await Doc.RemoveAll();
        using (AsModerator()) (await Doc.All()).Select(d => d.Id).Should().Equal(hidden.Id);
    }
}
