using System.Net;
using System.Text.Json;
using AwesomeAssertions;
using Xunit;

namespace Koan.Web.Auth.Integration.Tests;

/// <summary>
/// The Test provider stands behind one gate (TestProviderGate): on in Development; outside it only when enabled; in
/// Production only when enabled and the magic is unlocked. Off, it is absent: its endpoints are not in the application
/// (404 from routing) and its providers are not offered.
/// </summary>
public sealed class TestProviderGateSpec
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Development_serves_the_simulator_by_default()
        => await Expect("Development", [], serves: true);

    [Theory]
    [InlineData("Staging")]
    [InlineData("Test")]
    public async Task Outside_development_the_simulator_serves_only_when_enabled(string environment)
    {
        await Expect(environment, [], serves: false);
        await Expect(environment, new() { ["Koan:Web:Auth:TestProvider:Enabled"] = "true" }, serves: true);
    }

    [Fact]
    public async Task Production_needs_the_simulator_enabled_and_the_magic_unlocked()
    {
        await Expect("Production", new() { ["Koan:Web:Auth:TestProvider:Enabled"] = "true" }, serves: false);
        await Expect("Production", new() { ["Koan:AllowMagicInProduction"] = "true" }, serves: false);
        await Expect("Production", new()
        {
            ["Koan:Web:Auth:TestProvider:Enabled"] = "true",
            ["Koan:AllowMagicInProduction"] = "true",
        }, serves: true);
    }

    private static async Task Expect(string environment, Dictionary<string, string?> settings, bool serves)
    {
        await using var app = await DevAuthSpec.App.Start(environment, settings);
        using var client = app.NewClient();

        using var login = await client.GetAsync("/.testoauth/login.html", Ct);
        using var token = await client.PostAsync("/.testoauth/token", new FormUrlEncodedContent([]), Ct);
        using var discovery = await client.GetAsync("/.well-known/auth/providers", Ct);
        using var document = JsonDocument.Parse(await discovery.Content.ReadAsStringAsync(Ct));
        var offered = document.RootElement.EnumerateArray().Select(p => p.GetProperty("id").GetString()).ToList();

        if (serves)
        {
            login.StatusCode.Should().Be(HttpStatusCode.OK, $"{environment} with {Describe(settings)} serves the simulator");
            offered.Should().Contain("test");
        }
        else
        {
            login.StatusCode.Should().Be(HttpStatusCode.NotFound, $"{environment} with {Describe(settings)} has no simulator");
            token.StatusCode.Should().Be(HttpStatusCode.NotFound);
            offered.Should().NotContain(["test", "test-oidc"]);
        }
    }

    private static string Describe(Dictionary<string, string?> settings)
        => settings.Count == 0 ? "nothing set" : string.Join(", ", settings.Select(s => $"{s.Key}={s.Value}"));
}
