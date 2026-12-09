using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Koan.Core;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Relationships;
using Koan.Web.Authorization;
using Koan.Web.Context;
using Koan.Web.Controllers;
using Koan.Web.Extensions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Koan.Web.WellKnown.Tests;

/// <summary>
/// DATA-0175 &amp; DATA-0176 Web coverage: <c>[Searchable]</c> REST <c>/search</c> without AI,
/// selective <c>?with=</c> relationship expansion, cross-<c>TKey</c> graph expansion, and
/// <c>409 Conflict</c> refusal on <see cref="DeleteBehavior.Restrict"/>.
/// </summary>
public sealed class SearchableAndSelectiveWithSpec
{
    [Fact]
    public async Task Searchable_entity_serves_GET_search_without_AI_and_enforces_EntityAccess()
    {
        using var host = await StartHost();

        await new SearchableArticle { Id = "a-1", OwnerId = "alice", Title = "Copper Lanterns", Body = "Glass shade for the porch" }.Save();
        await new SearchableArticle { Id = "a-2", OwnerId = "bob", Title = "Copper Kettles", Body = "Boils water near the lantern" }.Save();
        await new SearchableArticle { Id = "a-3", OwnerId = "alice", Title = "Cedar Planter", Body = "Garden herbs" }.Save();

        var alice = ClientAs(host, "alice");
        var response = await alice.GetAsync("/api/searchable-articles/search?q=lantern", TestContext.Current.CancellationToken);
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var hits = await response.Content.ReadFromJsonAsync<SearchHitDto<SearchableArticle>[]>(TestContext.Current.CancellationToken);
        hits.Should().NotBeNull();
        hits!.Select(h => h.Item.Id).Should().Equal("a-1");

        var missingQ = await alice.GetAsync("/api/searchable-articles/search", TestContext.Current.CancellationToken);
        missingQ.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Selective_with_and_cross_TKey_all_expand_expected_relationships()
    {
        using var host = await StartHost();

        await new NumericCustomer { Id = 42, Name = "Ada Lovelace" }.Save();
        await new CrossKeyInvoice { Id = "inv-1", CustomerId = 42, Reference = "INV-001" }.Save();
        var tagId = Guid.NewGuid();
        await new CrossKeyTag { Id = tagId, InvoiceId = "inv-1", Label = "urgent" }.Save();

        var client = host.GetTestClient();

        // Selective ?with=customer expands only Parent CustomerId, not Child CrossKeyTag.
        var selectiveJson = await client.GetStringAsync("/api/cross-invoices/inv-1?with=customer", TestContext.Current.CancellationToken);
        using (var doc = JsonDocument.Parse(selectiveJson))
        {
            var root = doc.RootElement;
            root.GetProperty("entity").GetProperty("reference").GetString().Should().Be("INV-001");
            root.GetProperty("parents").TryGetProperty("CustomerId", out var customer).Should().BeTrue();
            customer.GetProperty("name").GetString().Should().Be("Ada Lovelace");
            if (root.TryGetProperty("children", out var children))
            {
                children.EnumerateObject().Should().BeEmpty();
            }
        }

        // Cross-TKey ?with=all on string-keyed invoice expands int-keyed parent and Guid-keyed child.
        var allJson = await client.GetStringAsync("/api/cross-invoices/inv-1?with=all", TestContext.Current.CancellationToken);
        using (var doc = JsonDocument.Parse(allJson))
        {
            var root = doc.RootElement;
            root.GetProperty("parents").GetProperty("CustomerId").GetProperty("name").GetString().Should().Be("Ada Lovelace");
            var tags = root.GetProperty("children").GetProperty("CrossKeyTag").GetProperty("InvoiceId");
            tags.GetArrayLength().Should().Be(1);
            tags[0].GetProperty("label").GetString().Should().Be("urgent");
        }

        // Selective plural ?with=crosskeyinvoices on int-keyed customer expands string-keyed children.
        var customerChildrenJson = await client.GetStringAsync("/api/numeric-customers/42?with=crosskeyinvoices", TestContext.Current.CancellationToken);
        using (var doc = JsonDocument.Parse(customerChildrenJson))
        {
            var invoices = doc.RootElement.GetProperty("children").GetProperty("CrossKeyInvoice").GetProperty("CustomerId");
            invoices.GetArrayLength().Should().Be(1);
            invoices[0].GetProperty("id").GetString().Should().Be("inv-1");
        }
    }

    [Fact]
    public async Task Deleting_parent_with_restrict_children_returns_409_conflict_until_children_are_removed()
    {
        using var host = await StartHost();

        await new NumericCustomer { Id = 77, Name = "Grace Hopper" }.Save();
        await new CrossKeyInvoice { Id = "inv-restrict", CustomerId = 77, Reference = "INV-77" }.Save();

        var client = host.GetTestClient();

        var refused = await client.DeleteAsync("/api/numeric-customers/77", TestContext.Current.CancellationToken);
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await NumericCustomer.Get(77)).Should().NotBeNull("a restricted delete must preserve the parent");

        var deleteChild = await client.DeleteAsync("/api/cross-invoices/inv-restrict", TestContext.Current.CancellationToken);
        deleteChild.StatusCode.Should().Be(HttpStatusCode.OK);

        var deleteParent = await client.DeleteAsync("/api/numeric-customers/77", TestContext.Current.CancellationToken);
        deleteParent.StatusCode.Should().Be(HttpStatusCode.OK);
        (await NumericCustomer.Get(77)).Should().BeNull();
    }

    private static HttpClient ClientAs(IHost host, string subject)
    {
        var client = host.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Search-Subject", subject);
        return client;
    }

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
                services.AddKoanControllersFrom<SearchableArticlesController>();
                services.AddScoped<IWebContextContributor, SearchSubjectContext>();
            });
            web.Configure(_ => { });
        }).Build();
        await host.StartAsync(TestContext.Current.CancellationToken);
        return host;
    }

    private sealed record SearchHitDto<TEntity>(TEntity Item, double Score, string? Snippet = null);

    [Access(read: Access.Anyone)]
    public sealed class SearchableArticle : Entity
    {
        public string OwnerId { get; set; } = "";

        [Searchable(Weight = 2.0)]
        public string Title { get; set; } = "";

        [Searchable]
        public string Body { get; set; } = "";
    }

    public sealed class SearchableArticleAccess : EntityAccess<SearchableArticle>
    {
        public override IAccessFilter<SearchableArticle> Constrain(IAccessFilter<SearchableArticle> filter, AccessAction action)
            => action == AccessAction.Read
                ? filter.Where(article => article.OwnerId == CurrentUserId)
                : filter;
    }

    public sealed class SearchSubjectContext : IWebContextContributor
    {
        public ValueTask Contribute(WebContext context)
        {
            var subject = context.HttpContext.Request.Headers["X-Search-Subject"].ToString();
            if (!string.IsNullOrWhiteSpace(subject))
            {
                var identity = new ClaimsIdentity([new Claim("sub", subject)], "test");
                context.UsePrincipal(new ClaimsPrincipal(identity));
            }
            return ValueTask.CompletedTask;
        }
    }

    [Access(read: Access.Anyone, write: Access.Anyone, remove: Access.Anyone)]
    public sealed class NumericCustomer : Entity<int>
    {
        public string Name { get; set; } = "";
    }

    [Access(read: Access.Anyone, write: Access.Anyone, remove: Access.Anyone)]
    public sealed class CrossKeyInvoice : Entity
    {
        [Parent<NumericCustomer>(OnDelete = DeleteBehavior.Restrict)]
        public int CustomerId { get; set; }

        public string Reference { get; set; } = "";
    }

    [Access(read: Access.Anyone, write: Access.Anyone, remove: Access.Anyone)]
    public sealed class CrossKeyTag : Entity<Guid>
    {
        [Parent<CrossKeyInvoice>]
        public string InvoiceId { get; set; } = "";

        public string Label { get; set; } = "";
    }
}

[Route("api/searchable-articles")]
public sealed class SearchableArticlesController : EntityController<SearchableAndSelectiveWithSpec.SearchableArticle>;

[Route("api/numeric-customers")]
public sealed class NumericCustomersController : EntityController<SearchableAndSelectiveWithSpec.NumericCustomer>;

[Route("api/cross-invoices")]
public sealed class CrossInvoicesController : EntityController<SearchableAndSelectiveWithSpec.CrossKeyInvoice>;

[Route("api/cross-tags")]
public sealed class CrossTagsController : EntityController<SearchableAndSelectiveWithSpec.CrossKeyTag>;
