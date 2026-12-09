using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Koan.Core;
using Koan.Data.Core;
using Koan.Data.Core.Commands;
using Koan.Data.Core.Model;
using Koan.Web.Attributes;
using Koan.Web.Authorization;
using Koan.Web.Context;
using Koan.Web.Controllers;
using Koan.Web.Extensions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Koan.Web.WellKnown.Tests;

public sealed class CommandEndpointAndWritesAccessSpec
{
    [Fact]
    public async Task Command_endpoint_binds_route_and_body_enforces_access_and_handles_idempotency()
    {
        RefundOrderCommand.ResetExecutions();
        using var host = await Start();
        var orderId = $"ord-{Guid.CreateVersion7():n}";
        var path = $"/cmd-spec/orders/{orderId}/refund";

        // 1. Access enforcement: anonymous -> 401, non-operator -> 403
        using var anonClient = host.GetTestClient();
        using (var anonResp = await anonClient.PostAsync(path, JsonBody(new { amount = 10m, reason = "broken" })))
        {
            anonResp.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }

        using var userClient = Client(host, user: "alice");
        using (var userResp = await userClient.PostAsync(path, JsonBody(new { amount = 10m, reason = "broken" })))
        {
            userResp.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }

        RefundOrderCommand.ExecutionCount.Should().Be(0);

        // 2. Authorized operator with Idempotency-Key + route overrides body orderId
        using var opClient = Client(host, user: "op-1", role: "operator");
        var idemKey = $"idem-{Guid.CreateVersion7():n}";

        using (var firstReq = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = JsonBody(new { orderId = "forged-body-order", amount = 25m, reason = "damaged" })
        })
        {
            firstReq.Headers.Add("Idempotency-Key", idemKey);
            using var firstResp = await opClient.SendAsync(firstReq);
            firstResp.StatusCode.Should().Be(HttpStatusCode.OK);
            firstResp.Headers.Contains("Idempotent-Replayed").Should().BeFalse();

            var body = JsonNode.Parse(await firstResp.Content.ReadAsStringAsync())!.AsObject();
            body["orderId"]!.GetValue<string>().Should().Be(orderId, "route parameter must win over body");
            body["refunded"]!.GetValue<decimal>().Should().Be(25m);
        }

        RefundOrderCommand.ExecutionCount.Should().Be(1);

        // 3. Same Idempotency-Key + identical payload -> deterministic replay with Idempotent-Replayed: true
        using (var replayReq = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = JsonBody(new { orderId = "forged-body-order", amount = 25m, reason = "damaged" })
        })
        {
            replayReq.Headers.Add("Idempotency-Key", idemKey);
            using var replayResp = await opClient.SendAsync(replayReq);
            replayResp.StatusCode.Should().Be(HttpStatusCode.OK);
            replayResp.Headers.TryGetValues("Idempotent-Replayed", out var replayed).Should().BeTrue();
            replayed!.Should().ContainSingle().Which.Should().Be("true");

            var body = JsonNode.Parse(await replayResp.Content.ReadAsStringAsync())!.AsObject();
            body["orderId"]!.GetValue<string>().Should().Be(orderId);
            body["refunded"]!.GetValue<decimal>().Should().Be(25m);
        }

        RefundOrderCommand.ExecutionCount.Should().Be(1, "replay must not re-execute the command");

        // 4. Same Idempotency-Key + different payload -> 409 idempotency-conflict
        using (var conflictReq = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = JsonBody(new { orderId = "forged-body-order", amount = 99m, reason = "damaged" })
        })
        {
            conflictReq.Headers.Add("Idempotency-Key", idemKey);
            using var conflictResp = await opClient.SendAsync(conflictReq);
            conflictResp.StatusCode.Should().Be(HttpStatusCode.Conflict);
            var problem = JsonNode.Parse(await conflictResp.Content.ReadAsStringAsync())!.AsObject();
            problem["word"]!.GetValue<string>().Should().Be("idempotency-conflict");
        }

        RefundOrderCommand.ExecutionCount.Should().Be(1);
    }

    [Fact]
    public async Task Declared_writes_allows_non_admin_writing_permitted_fields_and_rejects_protected_property()
    {
        using var host = await Start();
        using var userClient = Client(host, user: "alice");

        // Permitted field only -> succeeds even though AdminNotes has [Access(write: "is:admin")]
        using (var okResp = await userClient.PostAsync("/cmd-spec/declared-notes", JsonBody(new { title = "Hi" })))
        {
            okResp.StatusCode.Should().Be(HttpStatusCode.Created, await okResp.Content.ReadAsStringAsync());
            var created = JsonNode.Parse(await okResp.Content.ReadAsStringAsync())!.AsObject();
            created["title"]!.GetValue<string>().Should().Be("Hi");
        }

        // Sending restricted property on the wire -> rejected
        using (var badResp = await userClient.PostAsync("/cmd-spec/declared-notes", JsonBody(new { title = "Hi", adminNotes = "x" })))
        {
            badResp.StatusCode.Should().BeOneOf(HttpStatusCode.BadRequest, HttpStatusCode.Forbidden);
        }
    }

    [Fact]
    public async Task Command_endpoint_forwards_custom_action_filter_attributes_from_command_record()
    {
        FilteredTestCommand.ResetExecutions();
        using var host = await Start();
        using var client = host.GetTestClient();

        using (var denied = await client.PostAsync("/api/test-filtered-cmd", JsonBody(new { message = "hello" })))
        {
            denied.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }

        FilteredTestCommand.ExecutionCount.Should().Be(0);

        using var allowedReq = new HttpRequestMessage(HttpMethod.Post, "/api/test-filtered-cmd")
        {
            Content = JsonBody(new { message = "hello" })
        };
        allowedReq.Headers.Add("X-Guard-Token", "secret");
        using var allowed = await client.SendAsync(allowedReq);
        allowed.StatusCode.Should().Be(HttpStatusCode.OK);
        allowed.Headers.TryGetValues("X-Filtered-By", out var stamped).Should().BeTrue();
        stamped!.Should().ContainSingle().Which.Should().Be(nameof(HeaderGuardAttribute));
        FilteredTestCommand.ExecutionCount.Should().Be(1);
    }

    private static StringContent JsonBody(object value)
        => new(System.Text.Json.JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");

    private static HttpClient Client(IHost host, string? user = null, string? role = null)
    {
        var client = host.GetTestClient();
        if (!string.IsNullOrEmpty(user)) client.DefaultRequestHeaders.Add("X-Cmd-Subject", user);
        if (!string.IsNullOrEmpty(role)) client.DefaultRequestHeaders.Add("X-Cmd-Role", role);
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
                services.AddKoanControllersFrom<DeclaredWriteSecretNotesController>();
                services.AddSingleton<IWebContextContributor, CommandSpecWebContext>();
            });
            web.Configure(_ => { });
        }).Build();
        await host.StartAsync(TestContext.Current.CancellationToken);
        return host;
    }
}

public sealed class CommandSpecWebContext : IWebContextContributor
{
    public ValueTask Contribute(WebContext context)
    {
        if (!context.HttpContext.Request.Path.StartsWithSegments("/cmd-spec"))
        {
            return ValueTask.CompletedTask;
        }

        var subject = context.HttpContext.Request.Headers["X-Cmd-Subject"].ToString();
        var role = context.HttpContext.Request.Headers["X-Cmd-Role"].ToString();
        if (subject.Length == 0 && role.Length == 0)
        {
            return ValueTask.CompletedTask;
        }

        var identity = new ClaimsIdentity("cmd-test");
        if (subject.Length > 0) identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, subject));
        if (role.Length > 0) identity.AddClaim(new Claim(ClaimTypes.Role, role));
        context.UsePrincipal(new ClaimsPrincipal(identity));
        return ValueTask.CompletedTask;
    }
}

public sealed record RefundOrderReceipt(string OrderId, decimal Refunded);

[Command("POST /cmd-spec/orders/{OrderId}/refund")]
[Access(all: "is:operator")]
public sealed record RefundOrderCommand(
    string OrderId,
    [Range(0.01, 10000)] decimal Amount,
    string? Reason = null) : ICommand<RefundOrderReceipt>
{
    private static int _executions;
    public static int ExecutionCount => Volatile.Read(ref _executions);
    public static void ResetExecutions() => Interlocked.Exchange(ref _executions, 0);

    public Task<Outcome<RefundOrderReceipt>> Run(CancellationToken ct)
    {
        Interlocked.Increment(ref _executions);
        return Task.FromResult<Outcome<RefundOrderReceipt>>(
            new Outcome<RefundOrderReceipt>.Done(new RefundOrderReceipt(OrderId, Amount)));
    }
}

[Access(read: Access.Anyone, write: Access.Anyone)]
public sealed class DeclaredWriteSecretNote : Entity
{
    public string Title { get; set; } = "";

    [Access(write: "is:admin")]
    public string? AdminNotes { get; set; }
}

[Route("cmd-spec/declared-notes")]
[Declared]
public sealed class DeclaredWriteSecretNotesController : EntityController<DeclaredWriteSecretNote>
{
    [HttpPost("")]
    [Writes(nameof(DeclaredWriteSecretNote.Title))]
    public override Task<IActionResult> Upsert(DeclaredWriteSecretNote model, CancellationToken ct)
        => base.Upsert(model, ct);
}

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class HeaderGuardAttribute : ActionFilterAttribute
{
    public override async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (!context.HttpContext.Request.Headers.TryGetValue("X-Guard-Token", out var value) || value != "secret")
        {
            context.Result = new StatusCodeResult(StatusCodes.Status403Forbidden);
            return;
        }

        context.HttpContext.Response.Headers["X-Filtered-By"] = nameof(HeaderGuardAttribute);
        await next();
    }
}

public sealed record FilteredTestResult(string Echo);

[Command("POST /api/test-filtered-cmd")]
[HeaderGuard]
public sealed record FilteredTestCommand(string Message) : ICommand<FilteredTestResult>
{
    private static int _executions;
    public static int ExecutionCount => Volatile.Read(ref _executions);
    public static void ResetExecutions() => Interlocked.Exchange(ref _executions, 0);

    public Task<Outcome<FilteredTestResult>> Run(CancellationToken ct)
    {
        Interlocked.Increment(ref _executions);
        return Task.FromResult<Outcome<FilteredTestResult>>(
            new Outcome<FilteredTestResult>.Done(new FilteredTestResult(Message)));
    }
}
