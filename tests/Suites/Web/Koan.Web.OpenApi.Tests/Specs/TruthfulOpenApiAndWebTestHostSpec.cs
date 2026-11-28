using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core;
using Koan.Data.Core.Commands;
using Koan.Data.Core.Model;
using Koan.Testing;
using Koan.Testing.Integration;
using Koan.Web.Attributes;
using Koan.Web.Authorization;
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Koan.Web.OpenApi.Tests;

public sealed class TruthfulOpenApiAndWebTestHostSpec
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task OpenApi_document_projects_entity_schemas_writes_patch_transitions_commands_and_field_policies()
    {
        await using var host = await KoanWebTestHost.Start(environment: "Development", ct: Ct);
        var json = await host.Client.GetStringAsync("/openapi/v1.json", Ct);
        var doc = JsonNode.Parse(json)!.AsObject();
        var paths = doc["paths"]!.AsObject();

        // 1. Exact TEntity response schemas + Problem + ETag / If-Match on versioned entity
        var getAllOp = paths["/api/truthful-orders"]!["get"]!.AsObject();
        var getAllSchema = ResolveSchema(doc, getAllOp["responses"]!["200"]!["content"]!["application/json"]!["schema"]);
        getAllSchema["type"]!.GetValue<string>().Should().Be("array");
        var itemSchema = ResolveSchema(doc, getAllSchema["items"]);
        var itemProps = itemSchema["properties"]!.AsObject();

        // [Secret] -> writeOnly: true, format: password; [Timestamp] -> readOnly: true; [IgnoreStorage] & Redact -> absent
        itemProps["apiSecret"]!.AsObject()["writeOnly"]!.GetValue<bool>().Should().BeTrue();
        itemProps["apiSecret"]!.AsObject()["format"]!.GetValue<string>().Should().Be("password");
        itemProps["createdAt"]!.AsObject()["readOnly"]!.GetValue<bool>().Should().BeTrue();
        itemProps.ContainsKey("scratch").Should().BeFalse("[IgnoreStorage] must be excluded from schema");
        itemProps.ContainsKey("redactedCode").Should().BeFalse("WirePolicy.Redact must be excluded from schema");

        var getByIdOp = paths["/api/truthful-orders/{id}"]!["get"]!.AsObject();
        var byIdSchema = ResolveSchema(doc, getByIdOp["responses"]!["200"]!["content"]!["application/json"]!["schema"]);
        byIdSchema["properties"]!.AsObject().ContainsKey("customer").Should().BeTrue();
        getByIdOp["responses"]!["200"]!["headers"]!.AsObject().ContainsKey("ETag").Should().BeTrue();
        getByIdOp["responses"]!["404"]!["content"]!.AsObject().ContainsKey("application/problem+json").Should().BeTrue();

        // 2. [Declared] [Writes] narrowed request schema, 201 Created, and bounded [Partitions] enum on set
        var declaredPostOp = paths["/api/declared-orders"]!["post"]!.AsObject();
        var declaredPostReq = ResolveSchema(doc, declaredPostOp["requestBody"]!["content"]!["application/json"]!["schema"]);
        declaredPostReq["additionalProperties"]!.GetValue<bool>().Should().BeFalse();
        declaredPostReq["properties"]!.AsObject().Select(p => p.Key).Should().BeEquivalentTo(["customer"]);
        declaredPostReq["required"]!.AsArray().Select(n => n!.GetValue<string>()).Should().Contain("customer");
        declaredPostOp["responses"]!.AsObject().ContainsKey("201").Should().BeTrue();

        var setParam = declaredPostOp["parameters"]!.AsArray()
            .Select(p => p!.AsObject())
            .Single(p => p["name"]?.GetValue<string>() == "set");
        setParam["schema"]!["enum"]!.AsArray().Select(v => v!.GetValue<string>())
            .Should().BeEquivalentTo(["active", "archive"]);

        // 3. Patch media types (application/json, application/merge-patch+json, application/json-patch+json) + If-Match
        var declaredPatchOp = paths["/api/declared-orders/{id}"]!["patch"]!.AsObject();
        var patchContent = declaredPatchOp["requestBody"]!["content"]!.AsObject();
        patchContent.ContainsKey("application/json").Should().BeTrue();
        patchContent.ContainsKey("application/merge-patch+json").Should().BeTrue();
        patchContent.ContainsKey("application/json-patch+json").Should().BeTrue();

        var mergePatchSchema = ResolveSchema(doc, patchContent["application/merge-patch+json"]!["schema"]);
        mergePatchSchema["properties"]!.AsObject().Select(p => p.Key).Should().BeEquivalentTo(["customer"]);

        var jsonPatchSchema = ResolveSchema(doc, patchContent["application/json-patch+json"]!["schema"]);
        jsonPatchSchema["type"]!.GetValue<string>().Should().Be("array");
        jsonPatchSchema["items"]!["properties"]!["op"]!["enum"]!.AsArray()
            .Select(v => v!.GetValue<string>()).Should().Contain(new[] { "add", "remove", "replace" });

        declaredPatchOp["parameters"]!.AsArray()
            .Select(p => p!.AsObject()["name"]?.GetValue<string>())
            .Should().Contain("If-Match");

        // 4. Lifecycle.States transition route
        var approveOp = paths["/api/truthful-orders/{id}/approve"]!["post"]!.AsObject();
        approveOp["responses"]!.AsObject().ContainsKey("200").Should().BeTrue();
        approveOp["responses"]!.AsObject().ContainsKey("409").Should().BeTrue();
        approveOp["responses"]!["409"]!["content"]!.AsObject().ContainsKey("application/problem+json").Should().BeTrue();

        // 5. [Command] route with Idempotency-Key header, body minus route params, TResult response, Problem 400/409
        var cmdOp = paths["/api/truthful-orders/{OrderId}/refund"]!["post"]!.AsObject();
        cmdOp["parameters"]!.AsArray()
            .Select(p => p!.AsObject())
            .Any(p => p["name"]?.GetValue<string>() == "Idempotency-Key" && p["in"]?.GetValue<string>() == "header")
            .Should().BeTrue();
        var cmdBody = ResolveSchema(doc, cmdOp["requestBody"]!["content"]!["application/json"]!["schema"]);
        cmdBody["properties"]!.AsObject().ContainsKey("amount").Should().BeTrue();
        cmdBody["properties"]!.AsObject().ContainsKey("orderId").Should().BeFalse("route param is bound from path");
        var cmdResult = ResolveSchema(doc, cmdOp["responses"]!["200"]!["content"]!["application/json"]!["schema"]);
        cmdResult["properties"]!.AsObject().ContainsKey("amount").Should().BeTrue();
        cmdOp["responses"]!.AsObject().ContainsKey("409").Should().BeTrue();
    }

    [Fact]
    public async Task KoanWebTestHost_authenticates_caller_and_advances_clock_for_ttl_expiry()
    {
        await using var host = await KoanWebTestHost.Start(ct: Ct);
        using var alice = host.AsUser("alice", roles: ["approver"]);
        using var bob = host.AsUser("bob");

        // 1. Principal with role "approver" passes transition & [Command] gates, while bob is 403 Forbidden
        var createdOrder = await alice.PostAsJsonAsync("/api/truthful-orders", new { id = "ord-1", customer = "Acme" }, Ct);
        createdOrder.StatusCode.Should().Be(HttpStatusCode.OK);
        (await bob.PostAsync("/api/truthful-orders/ord-1/approve", content: null, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await alice.PostAsync("/api/truthful-orders/ord-1/approve", content: null, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        // 2. FakeTimeProvider governs [Ttl, ExpiresAfter("1h")] over HTTP
        var createdSession = await alice.PostAsJsonAsync("/api/web-test-sessions", new { id = "sess-1", label = "short" }, Ct);
        createdSession.StatusCode.Should().Be(HttpStatusCode.OK);
        (await alice.GetAsync("/api/web-test-sessions/sess-1", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        host.AdvanceTime(TimeSpan.FromHours(1));
        (await alice.GetAsync("/api/web-test-sessions/sess-1", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private static JsonObject ResolveSchema(JsonObject doc, JsonNode? node)
    {
        node.Should().NotBeNull();
        var obj = node!.AsObject();
        if (obj["$ref"]?.GetValue<string>() is { } reference
            && reference.StartsWith("#/components/schemas/", StringComparison.Ordinal))
        {
            var name = reference["#/components/schemas/".Length..];
            return doc["components"]!["schemas"]![name]!.AsObject();
        }

        return obj;
    }
}

public enum TruthfulOrderStatus
{
    Draft,
    Approved
}

[StorageName("truthful_orders")]
public sealed class TruthfulOrder : Entity, IConfiguredEntity
{
    public string Customer { get; set; } = "";
    public TruthfulOrderStatus Status { get; set; } = TruthfulOrderStatus.Draft;

    [Secret]
    public string ApiSecret { get; set; } = "";

    [Timestamp]
    public DateTimeOffset CreatedAt { get; set; }

    [IgnoreStorage]
    public string Scratch { get; set; } = "";

    [Privileged(Wire = WirePolicy.Redact)]
    public string RedactedCode { get; set; } = "";

    [Version]
    public long RowVersion { get; set; }

    public static void Configure() => TruthfulOrder.Lifecycle.States(o => o.Status, s => s
        .Initial(TruthfulOrderStatus.Draft)
        .On("approve", from: TruthfulOrderStatus.Draft, to: TruthfulOrderStatus.Approved, access: "role:approver"));
}

[Route("api/truthful-orders")]
public sealed class TruthfulOrdersController : EntityController<TruthfulOrder>;

[Route("api/declared-orders")]
[Declared]
[Partitions("active", "archive")]
public sealed class DeclaredOrdersController : EntityWriteController<TruthfulOrder>
{
    [HttpPost("")]
    [Writes(nameof(TruthfulOrder.Customer), Required = [nameof(TruthfulOrder.Customer)])]
    public override Task<IActionResult> Upsert(TruthfulOrder model, CancellationToken ct) => base.Upsert(model, ct);

    [HttpPatch("{id}")]
    [Writes(nameof(TruthfulOrder.Customer))]
    public override Task<IActionResult> Patch(string id, CancellationToken ct) => base.Patch(id, ct);
}

public sealed record TruthfulRefundReceipt(string OrderId, decimal Amount);

[Command("POST /api/truthful-orders/{OrderId}/refund")]
[Access(all: "role:approver")]
public sealed record TruthfulRefundCommand(string OrderId, decimal Amount, string? Reason = null) : ICommand<TruthfulRefundReceipt>
{
    public Task<Outcome<TruthfulRefundReceipt>> Run(CancellationToken ct)
        => Task.FromResult<Outcome<TruthfulRefundReceipt>>(
            new Outcome<TruthfulRefundReceipt>.Done(new TruthfulRefundReceipt(OrderId, Amount)));
}

[StorageName("web_test_ttl_sessions")]
public sealed class WebTestTtlSession : Entity
{
    public string Label { get; set; } = "";

    [Ttl]
    [ExpiresAfter("1h")]
    public DateTimeOffset? ExpiresAt { get; set; }
}

[Route("api/web-test-sessions")]
public sealed class WebTestSessionsController : EntityController<WebTestTtlSession>;

[StorageName("guid_conformance_items")]
public sealed class GuidConformanceItem : Entity<Guid>
{
    public string Label { get; set; } = "";
}

/// <summary>Verifies <see cref="EntityConformanceSpecs{TEntity, TKey}"/> with a non-string key on InMemory.</summary>
public sealed class GuidConformanceItemSpecs : EntityConformanceSpecs<GuidConformanceItem, Guid>
{
    protected override GuidConformanceItem NewValid() => new() { Label = "guid-item" };

    protected override void Configure(IDictionary<string, string?> settings)
        => settings["Koan:Data:Sources:Default:Adapter"] = "inmemory";
}
