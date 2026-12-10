using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using AwesomeAssertions;
using GardenCoop.Infrastructure;
using GardenCoop.Models;

namespace Koan.Samples.GardenCoop.C03.Tests;

/// <summary>
/// The chapter README promises "admin-only deletes". Every entity that accepts writes declares a remove gate,
/// so a member who may write a Reminder still cannot delete it, and an admin can.
/// </summary>
public sealed class GardenCoopC03RemoveGateSpec(GardenCoopC03Fixture fixture)
    : IClassFixture<GardenCoopC03Fixture>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    [Fact]
    public async Task A_member_who_can_write_a_reminder_cannot_remove_it_and_an_admin_can()
    {
        var ct = TestContext.Current.CancellationToken;
        using var steward = await fixture.CreateAuthenticatedClient("riley", GardenSeeder.RiversideTenantId, ct: ct);
        using var member = await fixture.CreateAuthenticatedClient("mara", GardenSeeder.RiversideTenantId, ct: ct);
        using var admin = await fixture.CreateAuthenticatedClient("admin", GardenSeeder.RiversideTenantId, ct: ct);

        var plotResponse = await steward.PostAsJsonAsync("/api/garden/plots", new Plot { Name = "Remove Gate Bed" }, ct);
        plotResponse.EnsureSuccessStatusCode();
        var plot = await plotResponse.Content.ReadFromJsonAsync<Plot>(Json, ct);

        var created = await member.PostAsJsonAsync("/api/garden/reminders", new Reminder { PlotId = plot!.Id, Notes = "water" }, ct);
        created.EnsureSuccessStatusCode();
        var reminder = await created.Content.ReadFromJsonAsync<Reminder>(Json, ct);

        (await member.DeleteAsync($"/api/garden/reminders/{reminder!.Id}", ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await steward.DeleteAsync($"/api/garden/reminders/{reminder.Id}", ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await admin.DeleteAsync($"/api/garden/reminders/{reminder.Id}", ct)).IsSuccessStatusCode.Should().BeTrue();
    }
}
