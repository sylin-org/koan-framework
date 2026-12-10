using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Claims;
using AwesomeAssertions;
using Koan.Core;
using Koan.Data.Core;
using Koan.Data.Core.Commands;
using Koan.Data.Core.Model;
using Koan.Web.Authorization;
using Koan.Web.Context;
using Koan.Web.Controllers;
using Koan.Web.Extensions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Koan.Web.WellKnown.Tests;

public sealed class EntityGateSpec
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_caller_the_entity_gate_refuses_receives_a_refusal_and_no_admission()
    {
        using var host = await StartHost();
        using var scope = host.Services.CreateScope();
        var gate = scope.ServiceProvider.GetRequiredService<IEntityGate>();

        var admission = await gate.Admit<GatedNote>(new ClaimsPrincipal(), EntityAuthorizeActions.Write, Ct);

        admission.Admitted.Should().BeNull();
        admission.Refused.Should().NotBeNull();
        admission.Refused!.Kind.Should().Be(ReasonKind.Gated);
    }

    [Fact]
    public async Task A_caller_the_entity_gate_admits_holds_an_admission_naming_the_caller_the_action_and_its_rows()
    {
        using var host = await StartHost();
        using var scope = host.Services.CreateScope();
        var gate = scope.ServiceProvider.GetRequiredService<IEntityGate>();

        var admission = await gate.Admit<FloorNote>(Person("bob"), EntityAuthorizeActions.Read, Ct);

        admission.Refused.Should().BeNull();
        var admitted = admission.Admitted!;
        admitted.Caller.FindFirst(ClaimTypes.NameIdentifier)!.Value.Should().Be("bob");
        admitted.Action.Should().Be(EntityAuthorizeActions.Read);
        admitted.Rows.Should().NotBeNull("the Entity constrains what a caller reads");
        admitted.Fields.Should().NotBeNull();
    }

    [Fact]
    public void An_admission_can_only_be_issued_by_the_gate()
    {
        var shapes = new[] { typeof(Admitted<FloorNote>), typeof(Admission<FloorNote>) };

        foreach (var shape in shapes)
        {
            shape.IsSealed.Should().BeTrue($"{shape.Name} cannot be derived to forge one");
            shape.GetConstructors(BindingFlags.Public | BindingFlags.Instance).Should().BeEmpty($"{shape.Name} has no public constructor");
            shape.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Where(method => shapes.Contains(method.ReturnType)
                    || (method.ReturnType.IsGenericType && method.ReturnType.GetGenericArguments().Any(argument => shapes.Contains(argument))))
                .Should().BeEmpty($"{shape.Name} has no public factory");
        }
    }

    [Fact]
    public async Task The_read_verbs_of_an_admission_see_only_the_rows_the_Entity_lets_the_caller_read()
    {
        using var host = await StartHost();
        var alices = await new FloorNote { OwnerId = "alice", Text = "Alice's" }.Save(Ct);
        var bobs = await new FloorNote { OwnerId = "bob", Text = "Bob's" }.Save(Ct);
        using var scope = host.Services.CreateScope();
        var gate = scope.ServiceProvider.GetRequiredService<IEntityGate>();

        var admitted = (await gate.Admit<FloorNote>(Person("bob"), EntityAuthorizeActions.Read, Ct)).Admitted!;

        (await admitted.Get(alices.Id, Ct)).Should().BeNull();
        (await admitted.Get(bobs.Id, Ct))!.Text.Should().Be("Bob's");
        var listed = await admitted.Query(ct: Ct);
        listed.Should().Contain(note => note.Id == bobs.Id);
        listed.Should().NotContain(note => note.OwnerId == "alice");
        (await admitted.Reaches(alices, Ct)).Should().BeFalse();
    }

    [Fact]
    public async Task An_update_through_an_admission_cannot_reach_a_row_the_read_constraint_hides()
    {
        using var host = await StartHost();
        var alices = await new FloorNote { OwnerId = "alice", Text = "Alice's original" }.Save(Ct);
        using var scope = host.Services.CreateScope();
        var gate = scope.ServiceProvider.GetRequiredService<IEntityGate>();

        var admitted = (await gate.Admit<FloorNote>(Person("bob"), EntityAuthorizeActions.Write, Ct)).Admitted!;
        var outcome = await admitted.Upsert(new FloorNote { Id = alices.Id, OwnerId = "alice", Text = "Overwritten" }, Ct);

        outcome.Should().BeOfType<Outcome<FloorNote>.Refused>()
            .Which.Reason.Kind.Should().Be(ReasonKind.Absent);
        (await FloorNote.Get(alices.Id, Ct))!.Text.Should().Be("Alice's original");
    }

    [Fact]
    public async Task An_update_route_cannot_replace_a_row_the_read_constraint_hides_even_without_an_update_constraint()
    {
        using var host = await StartHost();
        var alices = await new FloorNote { OwnerId = "alice", Text = "Alice's original" }.Save(Ct);
        var client = host.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Gate-Subject", "bob");

        var replaced = await client.PutAsJsonAsync($"/gate-spec/floor/{alices.Id}",
            new { ownerId = "alice", text = "Overwritten" }, Ct);
        var patched = await client.PatchAsJsonAsync($"/gate-spec/floor/{alices.Id}",
            new { text = "Patched" }, Ct);

        replaced.StatusCode.Should().Be(HttpStatusCode.NotFound);
        patched.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await FloorNote.Get(alices.Id, Ct))!.Text.Should().Be("Alice's original");
    }

    [Fact]
    public async Task An_update_route_still_replaces_a_row_the_caller_can_read()
    {
        using var host = await StartHost();
        var bobs = await new FloorNote { OwnerId = "bob", Text = "Bob's original" }.Save(Ct);
        var client = host.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Gate-Subject", "bob");

        var replaced = await client.PutAsJsonAsync($"/gate-spec/floor/{bobs.Id}",
            new { ownerId = "bob", text = "Bob's edit" }, Ct);

        replaced.IsSuccessStatusCode.Should().BeTrue(await replaced.Content.ReadAsStringAsync(Ct));
        (await FloorNote.Get(bobs.Id, Ct))!.Text.Should().Be("Bob's edit");
    }

    private static ClaimsPrincipal Person(string subject)
        => new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, subject)], "gate-spec"));

    private static async Task<IHost> StartHost()
    {
        var host = Host.CreateDefaultBuilder().ConfigureWebHost(web =>
        {
            web.UseTestServer();
            web.UseSetting("Koan:BackgroundServices:Enabled", "false");
            web.UseEnvironment("Test");
            web.ConfigureServices(services =>
            {
                services.AddKoan();
                services.AddKoanControllersFrom<FloorNoteController>();
                services.AddScoped<IWebContextContributor, GateSpecContext>();
            });
            web.Configure(_ => { });
        }).Build();
        await host.StartAsync(Ct);
        return host;
    }
}

public sealed class FloorNote : Entity
{
    public string OwnerId { get; set; } = "";
    public string Text { get; set; } = "";
}

/// <summary>Constrains reads to the caller's own rows and declares nothing for writes: the read constraint is the floor.</summary>
public sealed class FloorNoteAccess : EntityAccess<FloorNote>
{
    public override IAccessFilter<FloorNote> Constrain(IAccessFilter<FloorNote> filter, AccessAction action)
        => action == AccessAction.Read ? filter.Where(note => note.OwnerId == CurrentUserId) : filter;
}

[Route("gate-spec/floor")]
public sealed class FloorNoteController : EntityController<FloorNote>;

public sealed class GatedNote : Entity
{
    public string Text { get; set; } = "";
}

public sealed class GatedNoteAccess : EntityAccess<GatedNote>
{
    protected override ActionGate WriteGate => Gate.Authenticated;
}

public sealed class GateSpecContext : IWebContextContributor
{
    public ValueTask Contribute(WebContext context)
    {
        if (!context.HttpContext.Request.Path.StartsWithSegments("/gate-spec")) return ValueTask.CompletedTask;
        var subject = context.HttpContext.Request.Headers["X-Gate-Subject"].ToString();
        if (subject.Length == 0) return ValueTask.CompletedTask;
        context.UsePrincipal(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, subject)], "gate-spec")));
        return ValueTask.CompletedTask;
    }
}
