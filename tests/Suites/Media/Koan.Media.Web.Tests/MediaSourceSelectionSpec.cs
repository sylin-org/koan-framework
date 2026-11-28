using AwesomeAssertions;
using Koan.Media.Web.Routing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Media.Web.Tests;

public sealed class MediaSourceSelectionSpec
{
    [Fact]
    public void One_media_entity_becomes_the_default_source()
    {
        var services = new ServiceCollection();

        var selection = MediaSourceDiscovery.RegisterDefault(services, [typeof(ScopedMedia)]);

        selection.CandidateCount.Should().Be(1);
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IMediaSource>().Should().BeOfType<MediaEntitySource<ScopedMedia>>();
    }

    [Fact]
    public void Explicit_source_dominates_automatic_discovery()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IMediaSource, TestMediaSource>();

        MediaSourceDiscovery.RegisterDefault(services, [typeof(ScopedMedia)]);

        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IMediaSource>().Should().BeOfType<TestMediaSource>();
    }

    [Fact]
    public void Multiple_media_entities_compose_without_clobbering()
    {
        var services = new ServiceCollection();
        var selection = MediaSourceDiscovery.RegisterDefault(services, [typeof(ScopedMedia), typeof(SecondaryMedia)]);

        selection.CandidateCount.Should().Be(2);
        selection.SourceRegistered.Should().BeTrue();

        using var provider = services.BuildServiceProvider();
        var resolver = provider.GetRequiredService<IMediaSourceResolver>();
        resolver.Registrations.Select(r => r.Name).Should().Contain([nameof(ScopedMedia), nameof(SecondaryMedia)]);
        resolver.Resolve(nameof(ScopedMedia)).Should().BeOfType<MediaEntitySource<ScopedMedia>>();
        resolver.Resolve(nameof(SecondaryMedia)).Should().BeOfType<MediaEntitySource<SecondaryMedia>>();

        provider.GetRequiredService<IMediaSource>().Should().BeOfType<CompositeMediaSource>();
    }

    [Fact]
    public void AddMediaSource_is_additive_and_preserves_earlier_registrations()
    {
        var services = new ServiceCollection();
        services.AddMediaSource<ScopedMedia>("photos");
        services.AddMediaSource<SecondaryMedia>("avatars");

        using var provider = services.BuildServiceProvider();
        var resolver = provider.GetRequiredService<IMediaSourceResolver>();
        resolver.Registrations.Should().HaveCount(2);
        resolver.Resolve("photos").Should().BeOfType<MediaEntitySource<ScopedMedia>>();
        resolver.Resolve("avatars").Should().BeOfType<MediaEntitySource<SecondaryMedia>>();
        provider.GetRequiredService<IMediaSource>().Should().BeOfType<CompositeMediaSource>();
    }

    private sealed class TestMediaSource : IMediaSource
    {
        public Task<MediaSourceHandle?> OpenAsync(string id, CancellationToken ct = default)
            => Task.FromResult<MediaSourceHandle?>(null);
    }
}
