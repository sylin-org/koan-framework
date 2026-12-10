using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Koan.Core;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Web.Authorization;
using Koan.Web.Context;
using Koan.Web.Controllers;
using Koan.Web.Extensions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Koan.Web.WellKnown.Tests;

/// <summary>SEC-0043: the entity search route reads through the gate's admission: the caller's row bound and field projection apply to every hit.</summary>
public sealed class EntitySearchRouteAdmissionSpec
{
    [Fact]
    public async Task Search_hits_leave_out_a_member_the_caller_may_not_read()
    {
        using var host = await Start();
        await new GatedSearchNote { Id = "n-1", OwnerId = "alice", Title = "Copper lantern", PrivateNote = "vault-secret" }.Save();

        var text = await Client(host, "alice").GetStringAsync("/api/gated-search-notes/search?q=lantern", TestContext.Current.CancellationToken);

        text.Should().Contain("Copper lantern");
        text.Should().NotContain("vault-secret");
    }

    [Fact]
    public async Task Search_hits_carry_a_member_the_caller_may_read()
    {
        using var host = await Start();
        await new GatedSearchNote { Id = "n-1", OwnerId = "alice", Title = "Copper lantern", PrivateNote = "vault-secret" }.Save();

        var text = await Client(host, "alice", "admin").GetStringAsync("/api/gated-search-notes/search?q=lantern", TestContext.Current.CancellationToken);

        text.Should().Contain("vault-secret");
    }

    [Fact]
    public async Task Search_hits_stay_within_the_rows_the_caller_may_read()
    {
        using var host = await Start();
        await new GatedSearchNote { Id = "n-1", OwnerId = "alice", Title = "Copper lantern" }.Save();
        await new GatedSearchNote { Id = "n-2", OwnerId = "bob", Title = "Brass lantern" }.Save();

        var response = await Client(host, "alice").GetAsync("/api/gated-search-notes/search?q=lantern", TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        doc.RootElement.EnumerateArray().Select(hit => hit.GetProperty("item").GetProperty("id").GetString()).Should().Equal("n-1");
    }

    [Fact]
    public async Task Search_is_refused_to_a_caller_the_entity_does_not_admit()
    {
        using var host = await Start();
        await new ClosedSearchNote { Id = "c-1", Title = "Copper lantern" }.Save();

        var response = await Client(host, "alice").GetAsync("/api/closed-search-notes/search?q=lantern", TestContext.Current.CancellationToken);

        response.StatusCode.Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Search_snippets_leave_out_text_of_a_searched_member_the_caller_may_not_read()
    {
        using var host = await Start();
        await new SnippetSearchNote { Id = "s-1", Title = "Copper lantern", Secret = "hidden tunnel under the lantern vault" }.Save();

        var text = await Client(host, "alice").GetStringAsync("/api/snippet-search-notes/search?q=tunnel", TestContext.Current.CancellationToken);

        text.Should().NotContain("hidden tunnel");
        text.Should().NotContain("\"snippet\"");
    }

    [Fact]
    public async Task Search_snippets_are_carried_when_the_caller_may_read_every_searched_member()
    {
        using var host = await Start();
        await new SnippetSearchNote { Id = "s-1", Title = "Copper lantern", Secret = "hidden tunnel under the lantern vault" }.Save();

        var text = await Client(host, "alice", "admin").GetStringAsync("/api/snippet-search-notes/search?q=tunnel", TestContext.Current.CancellationToken);

        text.Should().Contain("\"snippet\"");
    }

    private static HttpClient Client(IHost host, string subject, string? role = null)
    {
        var client = host.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Search-Subject", subject);
        if (role is not null) client.DefaultRequestHeaders.Add("X-Search-Role", role);
        return client;
    }

    private static async Task<IHost> Start()
    {
        var host = Host.CreateDefaultBuilder().ConfigureWebHost(web =>
        {
            web.UseEnvironment("Test");
            web.UseTestServer();
            web.UseSetting("Koan:BackgroundServices:Enabled", "false");
            web.ConfigureServices(services =>
            {
                services.AddKoan();
                services.AddKoanControllersFrom<GatedSearchNotesController>();
                services.AddSingleton<IWebContextContributor, GatedSearchContext>();
            });
            web.Configure(_ => { });
        }).Build();
        await host.StartAsync(TestContext.Current.CancellationToken);
        return host;
    }

    [Access(read: Access.Anyone)]
    public sealed class GatedSearchNote : Entity
    {
        public string OwnerId { get; set; } = "";

        [Searchable]
        public string Title { get; set; } = "";

        [Access(read: "is:admin", write: "is:admin")]
        public string PrivateNote { get; set; } = "";
    }

    public sealed class GatedSearchNoteAccess : EntityAccess<GatedSearchNote>
    {
        public override IAccessFilter<GatedSearchNote> Constrain(IAccessFilter<GatedSearchNote> filter, AccessAction action)
            => action == AccessAction.Read
                ? filter.Where(note => note.OwnerId == CurrentUserId)
                : filter;
    }

    [Access(read: Access.Anyone)]
    [Searchable]
    public sealed class SnippetSearchNote : Entity
    {
        public string Title { get; set; } = "";

        [Access(read: "is:admin", write: "is:admin")]
        public string Secret { get; set; } = "";
    }

    [Access(read: "is:admin")]
    public sealed class ClosedSearchNote : Entity
    {
        [Searchable]
        public string Title { get; set; } = "";
    }

    public sealed class GatedSearchContext : IWebContextContributor
    {
        public ValueTask Contribute(WebContext context)
        {
            var request = context.HttpContext.Request;
            var subject = request.Headers["X-Search-Subject"].ToString();
            if (subject.Length == 0) return ValueTask.CompletedTask;
            var identity = new ClaimsIdentity([new Claim("sub", subject), new Claim(ClaimTypes.NameIdentifier, subject)], "test");
            var role = request.Headers["X-Search-Role"].ToString();
            if (role.Length > 0) identity.AddClaim(new Claim(ClaimTypes.Role, role));
            context.UsePrincipal(new ClaimsPrincipal(identity));
            return ValueTask.CompletedTask;
        }
    }
}

[Route("api/gated-search-notes")]
public sealed class GatedSearchNotesController : EntityController<EntitySearchRouteAdmissionSpec.GatedSearchNote>;

[Route("api/snippet-search-notes")]
public sealed class SnippetSearchNotesController : EntityController<EntitySearchRouteAdmissionSpec.SnippetSearchNote>;

[Route("api/closed-search-notes")]
public sealed class ClosedSearchNotesController : EntityController<EntitySearchRouteAdmissionSpec.ClosedSearchNote>;
