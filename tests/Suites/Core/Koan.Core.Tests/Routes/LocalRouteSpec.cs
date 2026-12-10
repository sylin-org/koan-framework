using Koan.Core.Routes;

namespace Koan.Core.Tests.Routes;

/// <summary>A route on this machine (core 5.4): resolved once, defaulted under <c>.koan</c>, never left.</summary>
public sealed class LocalRouteSpec : IDisposable
{
    private static readonly string Base = Path.Combine(Path.GetTempPath(), "koan-local-route-spec");

    public void Dispose()
    {
        if (Directory.Exists(Base)) Directory.Delete(Base, recursive: true);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("auto")]
    [InlineData(" AUTO ")]
    public void Nothing_configured_takes_the_default_under_koan(string? configured)
        => LocalRoute.Of(configured, "cache/cache.db", Base).Path
            .Should().Be(Path.GetFullPath(Path.Combine(Base, ".koan", "cache", "cache.db")));

    [Fact]
    public void A_relative_path_resolves_against_the_base_and_an_absolute_one_is_kept()
    {
        LocalRoute.Of("data/files", "storage", Base).Path.Should().Be(Path.GetFullPath(Path.Combine(Base, "data", "files")));
        var rooted = Path.Combine(Path.GetTempPath(), "elsewhere");
        LocalRoute.Of(rooted, "storage", Base).Path.Should().Be(Path.GetFullPath(rooted));
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData("..")]
    public void A_default_that_leaves_koan_is_refused(string defaultPath)
        => FluentActions.Invoking(() => LocalRoute.Of(null, defaultPath, Base)).Should().Throw<ArgumentException>();

    [Fact]
    public void A_path_placed_under_the_route_stays_under_it()
    {
        var route = LocalRoute.Of(null, "storage", Base);

        route.Combine("container", "ab", "key.txt").Should().Be(Path.Combine(route.Path, "container", "ab", "key.txt"));
        route.Combine("container", null, "").Should().Be(Path.Combine(route.Path, "container"));
        FluentActions.Invoking(() => route.Combine("../../outside")).Should().Throw<InvalidOperationException>()
            .WithMessage("*leaves the local route*");
        FluentActions.Invoking(() => route.Combine(Path.GetTempPath())).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void A_default_given_in_mixed_case_resolves_lower_case_under_koan()
        => LocalRoute.Of(null, "Data/Koan.SQLite", Base).Path
            .Should().Be(Path.GetFullPath(Path.Combine(Base, ".koan", "data", "koan.sqlite")));

    [Fact]
    public void Every_segment_placed_under_a_route_is_lower_case_and_the_routes_own_root_keeps_its_case()
    {
        var root = Path.Combine(Path.GetTempPath(), "Koan-Local-Route-MixedCase");
        var route = LocalRoute.Of(root, "storage", Base);

        var placed = route.Combine("Docs", "Report.PDF");

        placed.Should().Be(Path.Combine(Path.GetFullPath(root), "docs", "report.pdf"));
        placed.Should().StartWith(route.Path);
        placed.Replace('\\', '/').Should().EndWith("docs/report.pdf");
    }

    [Fact]
    public void A_configured_path_in_mixed_case_is_returned_exactly_as_written()
    {
        var configured = Path.Combine(Path.GetTempPath(), "Elsewhere", "My Data.DB");

        LocalRoute.Of(configured, "cache/cache.db", Base).Path.Should().Be(Path.GetFullPath(configured));
        LocalRoute.Of("Data/Files", "storage", Base).Path
            .Should().Be(Path.GetFullPath(Path.Combine(Base, "Data", "Files")));
    }

    [Fact]
    public void Spell_lower_cases_a_name_Koan_emits()
    {
        LocalRoute.Spell("Todo.JSON").Should().Be("todo.json");
        LocalRoute.Spell("Data/Koan.Sqlite").Should().Be("data/koan.sqlite");
    }

    [Fact]
    public void Same_path_ignores_a_trailing_separator()
    {
        var path = Path.Combine(Base, "same");

        LocalRoute.SamePath(path, path + Path.DirectorySeparatorChar).Should().BeTrue();
        LocalRoute.SamePath(path + Path.DirectorySeparatorChar, path).Should().BeTrue();
        LocalRoute.SamePath(path, Path.Combine(Base, "other")).Should().BeFalse();
        LocalRoute.SamePath(null, null).Should().BeTrue();
        LocalRoute.SamePath(path, null).Should().BeFalse();
    }

    [Fact]
    public void Two_spellings_differing_only_by_case_are_one_place_exactly_when_the_platform_folds_case()
    {
        var lower = Path.Combine(Base, "case", "store.db");
        var upper = Path.Combine(Base, "CASE", "Store.DB");

        LocalRoute.SamePath(lower, upper).Should().Be(LocalRoute.FoldsCase);
        (LocalRoute.Of(lower, "storage", Base).Identity == LocalRoute.Of(upper, "storage", Base).Identity)
            .Should().Be(LocalRoute.FoldsCase);
        LocalRoute.Of(lower, "storage", Base).Equals(LocalRoute.Of(upper, "storage", Base))
            .Should().Be(LocalRoute.FoldsCase);
    }

    [Fact]
    public void Routes_with_different_paths_have_different_identities()
        => LocalRoute.Of(Path.Combine(Base, "one"), "storage", Base).Identity
            .Should().NotBe(LocalRoute.Of(Path.Combine(Base, "two"), "storage", Base).Identity);

    [Fact]
    public void An_in_memory_route_is_named_and_has_no_directory()
    {
        var route = LocalRoute.InMemory("cache");

        route.IsInMemory.Should().BeTrue();
        route.ToString().Should().Be("memory:cache");
        route.Should().Be(LocalRoute.InMemory(" cache "));
        route.Should().NotBe(LocalRoute.Of("cache", "storage", Base));
        FluentActions.Invoking(() => route.Combine("x")).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Ensure_directory_creates_a_file_routes_parent()
    {
        var root = Path.Combine(Base, Guid.NewGuid().ToString("N"));
        try
        {
            var route = LocalRoute.Of(null, "cache/cache.db", root);
            route.EnsureDirectory(isFile: true).Should().Be(Path.GetDirectoryName(route.Path));
            Directory.Exists(Path.GetDirectoryName(route.Path)).Should().BeTrue();
            File.Exists(route.Path).Should().BeFalse();
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
