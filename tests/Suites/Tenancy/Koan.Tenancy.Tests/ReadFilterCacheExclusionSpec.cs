using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.Cache.Abstractions.Policies;
using Koan.Core.Capabilities;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Pipeline;
using Koan.Tenancy.Tests.Support;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Tenancy.Tests;

/// <summary>
/// DATA-0106 §5 — a <see cref="CacheableAttribute"/> entity hidden by a <b>non-equality</b> read filter is excluded from
/// caching, and that exclusion is the only thing standing between a viewer and a hidden row. The id-keyed cache
/// namespace is equality-by-construction; a viewer-context predicate (moderation) cannot be a cache-key segment, so a
/// moderator and a viewer compute the SAME key for the same id. If the entity were cached, the moderator's read would
/// populate that key and the viewer's read would hit it = LEAK. The contributor excludes the whole entity, so the viewer
/// goes to the store where the predicate hides the row. A Logical scope dimension, by contrast, keeps rows apart by
/// value. Hosted in the tenancy suite because it wires both Koan.Cache and the RowScoped adapter; the scopes are generic
/// fakes (no tenancy). Proven through a real <c>AddKoan()</c> boot (ARCH-0079).
/// </summary>
public sealed class ReadFilterCacheExclusionSpec : IDisposable
{
    private static readonly AsyncLocal<bool> _moderator = new();
    private static readonly AsyncLocal<string?> _region = new();

    public void Dispose()
    {
        _moderator.Value = false;
        _region.Value = null;
    }

    private static IDisposable AsModerator() => Set(_moderator, true, () => _moderator.Value);
    private static IDisposable InRegion(string region) => Set(_region, region, () => _region.Value);

    private static IDisposable Set<T>(AsyncLocal<T> slot, T value, Func<T> read)
    {
        var prev = read();
        slot.Value = value;
        return new Pop(() => slot.Value = prev);
    }

    private sealed class Pop(Action undo) : IDisposable { public void Dispose() => undo(); }

    private static IDisposable Isolate() => EntityContext.Partition("p" + Guid.CreateVersion7().ToString("n"));

    // The PURE-predicate shape: a [Cacheable] entity scoped ONLY by a contributor, with NO managed field. Its visibility
    // is a CLR property (Status). The cache-exclusion must ride the contributor's ExcludesFromCache (the managed
    // registry can't see it) — adversarial-review HIGH #2.
    [HostScoped]
    [Cacheable(300)]
    public sealed class PredVisDoc : Entity { public string Title { get; set; } = ""; public string Status { get; set; } = ""; }

    [HostScoped]
    [Cacheable(300)]
    public sealed class RegionDoc : Entity { public string Title { get; set; } = ""; }

    private sealed class PredVisReadContributor : IReadFilterContributor
    {
        public Filter? ReadFilter(Koan.Data.Core.Pipeline.ReadScopeInput input)
        {
            if (input.Entity.EntityType != typeof(PredVisDoc)) return null;
            if (_moderator.Value) return null;
            return Filter.On(FieldPath.Of("Status"), FilterOperator.Ne, FilterValue.Of("hidden"));
        }
        public DataIsolationRequirement RequiredIsolation => DataIsolationRequirement.RowScoped;
        public bool ExcludesFromCache(Type entityType) => entityType == typeof(PredVisDoc);
    }

    [Fact(DisplayName = "no leak: a [Cacheable] entity scoped ONLY by a pure-predicate contributor (no managed field) is cache-excluded")]
    public async Task Cacheable_with_a_pure_predicate_contributor_is_excluded()
    {
        // No managed field at all — exclusion must come from the contributor's ExcludesFromCache, not the managed
        // registry. Without that signal the entity is cached by id with no scope segment and viewer B hits viewer A's
        // entry (adversarial-review HIGH #2).
        await using var runtime = await TenancyRuntimeFixture.Create(
            extraSettings: new Dictionary<string, string?> { ["Koan:Tenancy:Posture"] = "Closed" },
            configureServices: s => s.AddSingleton<IReadFilterContributor>(new PredVisReadContributor()));
        runtime.ResetEntityCaches();
        using var _iso = Isolate();

        PredVisDoc hidden;
        using (AsModerator()) hidden = await new PredVisDoc { Title = "secret", Status = "hidden" }.Save();

        // The moderator reads it (this would populate the cache under key K if PredVisDoc were cached).
        using (AsModerator()) (await PredVisDoc.Get(hidden.Id))!.Title.Should().Be("secret");

        // A viewer computes the SAME key K (a pure-predicate axis contributes no key segment). Were it cached this is a
        // HIT and leaks the hidden row; the contributor's ExcludesFromCache excludes it, so the viewer hits the store →
        // the Status predicate hides it.
        (await PredVisDoc.Get(hidden.Id)).Should().BeNull();
    }

    [Fact(DisplayName = "no leak: a Logical scope dimension keeps a [Cacheable] entity's rows apart across its values")]
    public async Task Cacheable_rows_stay_apart_across_a_logical_dimension()
    {
        await using var runtime = await TenancyRuntimeFixture.Create(
            configureDeclarations: () => TenancySpecScope.Logical("region", () => _region.Value, type => type == typeof(RegionDoc)));
        runtime.ResetEntityCaches();
        using var _iso = Isolate();

        RegionDoc regional;
        using (InRegion("north"))
        {
            regional = await new RegionDoc { Title = "north-only" }.Save();
            (await RegionDoc.Get(regional.Id))!.Title.Should().Be("north-only");
        }

        using (InRegion("south"))
            (await RegionDoc.Get(regional.Id)).Should().BeNull();
    }
}
