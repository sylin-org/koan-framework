using AwesomeAssertions;
using Koan.Core.Hosting.App;
using Koan.Data.Abstractions;
using Koan.Data.Core;
using Koan.Identity.Roles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.Identity.Sqlite.Tests;

/// <summary>
/// The role claims that hold at any size, parameterized by size. The Contract suite runs them just past the bound each
/// proves (a page, a cache); the Saturation project links this file and runs them at thousands.
/// </summary>
internal static class RoleCrowds
{
    /// <summary>
    /// A role holds any number of members: each join writes its own row and leaves the role's document as it was,
    /// every member's bag compiles and evaluates, and the members read back a page at a time, each once.
    /// </summary>
    internal static async Task MembersJoinOneRole(int members, int pageSize)
    {
        var path = Path.Combine(Path.GetTempPath(), $"koan-role-crowd-{Guid.CreateVersion7():n}.db");
        try
        {
            await using var host = await RoleSqliteHost.Start(path, fast: true);
            using var app = AppHost.PushScope(host.Services);
            var roles = host.Services.GetRequiredService<RoleCollection>();
            const string key = "role:crowd";
            const string resource = "tangent:crowd";
            var role = await roles.Define(key, "Crowd", ["global:post"]);
            await roles.Overwrite(resource, OverwriteSubjectKind.Role, key, ["global:pin"], []);

            for (var i = 0; i < members; i++)
                (await roles.Add(key, Person(i))).Id.Should().Be(RoleMember.KeyFor(key, Person(i)));

            (await roles.Get(key))!.UpdatedAt.Should().Be(role.UpdatedAt, "a join writes its membership row, never the role");
            (await RoleMember.Count.Where(row => row.RoleKey == key, CountStrategy.Exact)).Should().Be(members);

            for (var i = 0; i < members; i++)
            {
                var bag = await roles.Bag(Person(i), true);
                bag.InRole(key).Should().BeTrue();
                var here = bag.On(resource, await roles.OverwritesFor(bag, resource), DateTimeOffset.UtcNow);
                here.Holds("global:post").Should().BeTrue();
                here.Holds("global:pin").Should().BeTrue();
            }

            var read = new List<string>();
            for (string? after = null; ;)
            {
                var page = await roles.Members(key, after, take: pageSize);
                read.AddRange(page.Items.Select(member => member.PersonId));
                if ((after = page.Next) is null) break;
            }

            read.Should().Equal(Enumerable.Range(0, members).Select(Person), "each member once, in person order");
        }
        finally { RoleSqliteHost.Delete(path); }

        static string Person(int i) => $"person:crowd:{i:D5}";
    }

    /// <summary>
    /// Nothing bounds how many overwrites an application holds: resources each with an everyone overwrite evaluate as
    /// Discord orders them through caches smaller than the set (<paramref name="cache"/>), and one resource holding
    /// more people's overwrites than a page evaluates each person by their own row.
    /// </summary>
    internal static async Task ManyResourcesEachWithAnEveryoneOverwrite(int resources, int cache, int pageSize, int crowdedPeople)
    {
        var path = Path.Combine(Path.GetTempPath(), $"koan-overwrite-many-{Guid.CreateVersion7():n}.db");
        try
        {
            await using var host = await RoleSqliteHost.Start(path, fast: true, new()
            {
                ["Koan:Identity:Roles:MaxCachedResources"] = cache.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["Koan:Identity:Roles:MaxCachedPersonOverwrites"] = cache.ToString(System.Globalization.CultureInfo.InvariantCulture),
            });
            using var app = AppHost.PushScope(host.Services);
            var roles = host.Services.GetRequiredService<RoleCollection>();
            host.Services.GetRequiredService<IOptions<RoleOptions>>().Value.MaxCachedResources.Should().Be(cache);
            await roles.Define("role:reader", "Reader", ["global:view", "global:post"]);
            await roles.Add("role:reader", "person:reader");
            for (var i = 0; i < resources; i++)
                await roles.Overwrite(Resource(i), OverwriteSubjectKind.Role, RoleTokens.Everyone, i % 2 == 0 ? [] : ["global:pin"], i % 2 == 0 ? ["global:post"] : []);

            var bag = await roles.Bag("person:reader", true);
            var visitor = await roles.Bag(null, false);
            for (var i = 0; i < resources; i++)
            {
                var here = bag.On(Resource(i), await roles.OverwritesFor(bag, Resource(i)), DateTimeOffset.UtcNow);
                here.Holds("global:view").Should().BeTrue();
                here.Holds("global:post").Should().Be(i % 2 != 0, "the everyone overwrite denies it on every other resource");
                here.Holds("global:pin").Should().Be(i % 2 != 0);
                if (i % 2 == 0) here.Explain("global:post").ContributingFacts.Single().Subject.Should().Be(RoleTokens.Everyone);
                visitor.On(Resource(i), await roles.OverwritesFor(visitor, Resource(i)), DateTimeOffset.UtcNow).Holds("global:pin").Should().Be(i % 2 != 0);
            }

            var everyone = new List<string>();
            for (string? after = null; ;)
            {
                var page = await roles.OverwritesOf(OverwriteSubjectKind.Role, RoleTokens.Everyone, after, take: pageSize);
                everyone.AddRange(page.Items.Select(row => row.ResourceId));
                if ((after = page.Next) is null) break;
            }

            everyone.Should().Equal(Enumerable.Range(0, resources).Select(Resource), "everyone holds one overwrite per resource, read a page at a time");

            const string crowded = "tangent:crowded";
            for (var i = 0; i < crowdedPeople; i++) await roles.Overwrite(crowded, OverwriteSubjectKind.Person, Visitor(i), [], ["global:view"]);
            var middle = crowdedPeople / 2;
            var denied = new RoleBag(Visitor(middle), true, ["role:reader"], ["global:view"]);
            var rows = await roles.OverwritesFor(denied, crowded);
            rows.Should().ContainSingle("a person's own overwrite is read by key, never with everyone else's").Which.SubjectId.Should().Be(Visitor(middle));
            denied.On(crowded, rows, DateTimeOffset.UtcNow).Holds("global:view").Should().BeFalse();
            var stranger = new RoleBag("person:stranger", true, ["role:reader"], ["global:view"]);
            stranger.On(crowded, await roles.OverwritesFor(stranger, crowded), DateTimeOffset.UtcNow).Holds("global:view").Should().BeTrue();
        }
        finally { RoleSqliteHost.Delete(path); }

        static string Resource(int i) => $"tangent:{i:D4}";
        static string Visitor(int i) => $"person:crowded:{i:D3}";
    }
}
