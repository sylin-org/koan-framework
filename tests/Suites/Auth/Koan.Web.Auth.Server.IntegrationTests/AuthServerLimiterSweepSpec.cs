using System;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.Data.Core;
using Koan.Web.Auth.Server.Protocol;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Web.Auth.Server.IntegrationTests;

/// <summary>
/// SEC-0006 D5 — the cleanup sweep removes expired dynamic clients and only those; the limiter treats an IPv6 /64 as one
/// source and keeps a hard ceiling on its key space.
/// </summary>
[Collection(AuthServerHostCollection.Name)]
public sealed class AuthServerLimiterSweepSpec : IClassFixture<OAuthFlowFixture>
{
    private readonly OAuthFlowFixture _fx;
    public AuthServerLimiterSweepSpec(OAuthFlowFixture fx) => _fx = fx;

    private static CancellationToken Ct => new CancellationTokenSource(TimeSpan.FromSeconds(15)).Token;

    [Fact]
    public async Task The_sweep_removes_expired_dynamic_clients_and_keeps_live_and_pre_registered_ones()
    {
        var now = DateTimeOffset.UtcNow;
        await new OAuthClient { Id = "sweep-dyn-expired", IsDynamic = true, CreatedUtc = now.AddDays(-100), ExpiresUtc = now.AddDays(-10) }.Save(Ct);
        await new OAuthClient { Id = "sweep-dyn-live", IsDynamic = true, CreatedUtc = now, ExpiresUtc = now.AddDays(10) }.Save(Ct);
        await new OAuthClient { Id = "sweep-static-expired", IsDynamic = false, CreatedUtc = now.AddDays(-100), ExpiresUtc = now.AddDays(-10) }.Save(Ct);

        await OAuthArtifactCleanupService.Sweep(_fx.Services.GetRequiredService<Koan.Data.Abstractions.IMaintenanceScopes>(), now, Ct);

        (await OAuthClient.Get("sweep-dyn-expired", Ct)).Should().BeNull("an expired dynamic client is garbage-collected");
        (await OAuthClient.Get("sweep-dyn-live", Ct)).Should().NotBeNull();
        (await OAuthClient.Get("sweep-static-expired", Ct)).Should().NotBeNull("only dynamic registrations are swept");
    }

    [Fact]
    public void An_ipv6_source_is_limited_as_its_slash_64()
    {
        var a = FixedWindowRateLimiter.SourceKey(IPAddress.Parse("2001:db8:1:2:aaaa:bbbb:cccc:dddd"));
        var b = FixedWindowRateLimiter.SourceKey(IPAddress.Parse("2001:db8:1:2:1:2:3:4"));
        var other = FixedWindowRateLimiter.SourceKey(IPAddress.Parse("2001:db8:1:3::1"));

        b.Should().Be(a);
        other.Should().NotBe(a);
        FixedWindowRateLimiter.SourceKey(IPAddress.Parse("192.0.2.7")).Should().Be("192.0.2.7");
    }

    [Fact]
    public void Rotating_inside_one_slash_64_shares_one_allowance()
    {
        var limiter = new FixedWindowRateLimiter();
        var now = DateTimeOffset.UtcNow;
        var admitted = Enumerable.Range(0, 5)
            .Count(i => limiter.TryAcquire(FixedWindowRateLimiter.SourceKey(IPAddress.Parse($"2001:db8::{i + 1}:0:0:1")), 2, TimeSpan.FromMinutes(1), now));
        // Different 16-bit groups in the interface half still share the /64 prefix 2001:db8:0:0.
        admitted.Should().Be(2);
    }

    [Fact]
    public void The_key_space_has_a_hard_ceiling_and_existing_sources_keep_their_allowance()
    {
        var limiter = new FixedWindowRateLimiter();
        var now = DateTimeOffset.UtcNow;
        var window = TimeSpan.FromMinutes(1);
        limiter.TryAcquire("known", 5, window, now).Should().BeTrue();
        for (var i = 0; i < 20_000; i++) limiter.TryAcquire("flood:" + i, 5, window, now);

        limiter.TryAcquire("brand-new", 5, window, now).Should().BeFalse("a full key space throttles a new source instead of growing");
        limiter.TryAcquire("known", 5, window, now).Should().BeTrue("a source already counted keeps its window");
        limiter.TryAcquire("brand-new", 5, window, now + window + TimeSpan.FromSeconds(1)).Should().BeTrue("expired windows are pruned");
    }
}
