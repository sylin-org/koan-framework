using Koan.Core.Routes;

namespace Koan.Core.Tests.Routes;

/// <summary>A route on this machine (core 5.4): resolved once, defaulted under <c>.koan</c>, never left.</summary>
public sealed class LocalRouteSpec
{
    private static readonly string Base = Path.Combine(Path.GetTempPath(), "koan-local-route-spec");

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
