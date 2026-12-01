using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Koan.Core;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Testing.Integration;
using Koan.Tests.MultiNodeContention.Support;
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Koan.Tests.MultiNodeContention.Specs;

public enum ContentionApprovalStatus
{
    Pending,
    Approved
}

/// <summary>
/// An approval that may be granted once. The stamp only records that the transition ran on the stored row: each racer
/// stamps its own copy from 0 to 1, so a lost update would also read 1. Exclusivity is proven by the answers (one 200,
/// nineteen 409), not by the stamp.
/// </summary>
public class ContentionApproval : Entity, IConfiguredEntity
{
    public string Title { get; set; } = "";

    public ContentionApprovalStatus Status { get; set; } = ContentionApprovalStatus.Pending;

    public int Approvals { get; set; }

    public static void Configure() => ContentionApproval.Lifecycle.States(approval => approval.Status, states => states
        .Initial(ContentionApprovalStatus.Pending)
        .On(TransitionRaceSpec.ApproveVerb,
            from: ContentionApprovalStatus.Pending,
            to: ContentionApprovalStatus.Approved,
            stamp: approval => approval.Approvals++));
}

[Route(TransitionRaceSpec.Route)]
public class ContentionApprovalsController : EntityController<ContentionApproval>;

/// <summary>
/// Twenty callers race <c>POST /{id}/approve</c> on one pending approval served by <c>EntityController&lt;T&gt;</c>
/// over SQLite. The transition may commit once: exactly one caller is answered 200 and the other nineteen 409 Conflict
/// (the transition no longer applies from the state the winner left), and the stored row is Approved.
/// <para>
/// Scope: the callers share one web host, so this proves the transition's exclusivity through that host's held write
/// over SQLite. It does not contend SQLite's file lock between replicas: <c>KoanWebTestHost</c> requests resolve Entity
/// statics through the process-wide <c>AppHost</c> attach (no per-request scope on the TestServer path), so several web
/// hosts in one process would all serve through whichever attached last. Cross-replica HTTP contention waits on that
/// harness gap.
/// </para>
/// </summary>
public sealed class TransitionRaceSpec
{
    public const string Route = "api/contention-approvals";
    public const string ApproveVerb = "approve";

    private const int CallerCount = 20;
    private const string ApprovalId = "approval-race";
    private const string Approver = "approver";
    private const string TransitionWord = "transition";
    private const string WordField = "word";
    private const string StatusField = "status";
    private const string ApprovalsField = "approvals";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Twenty_concurrent_approve_calls_yield_one_success_and_nineteen_conflicts()
    {
        using var store = SharedSqliteStore.Create();
        await using var host = await KoanWebTestHost.Start(settings: store.Settings(), ct: Ct);
        using var client = host.AsUser(Approver);

        using (var created = await client.PostAsJsonAsync($"/{Route}", new { id = ApprovalId, title = "Quarterly budget" }, Ct))
            created.StatusCode.Should().Be(HttpStatusCode.OK, await created.Content.ReadAsStringAsync(Ct));

        var answers = await Contention.ReleaseTogether(CallerCount, async _ =>
        {
            using var response = await client.PostAsync($"/{Route}/{ApprovalId}/{ApproveVerb}", content: null, Ct);
            return new Answer(response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
        }, Ct);

        var summary = string.Join("; ", answers.Select(static answer => $"{(int)answer.StatusCode} {answer.Body}"));
        answers.Where(static answer => answer.StatusCode == HttpStatusCode.OK)
            .Should().ContainSingle($"exactly one caller may approve; answers were: {summary}");
        var conflicts = answers.Where(static answer => answer.StatusCode == HttpStatusCode.Conflict).ToArray();
        conflicts.Should().HaveCount(CallerCount - 1, $"every other caller is refused as a conflict; answers were: {summary}");
        conflicts.Select(static conflict => JsonNode.Parse(conflict.Body)?[WordField]?.GetValue<string>())
            .Should().OnlyContain(static word => word == TransitionWord, "each refusal says the transition no longer applies");

        using var read = await client.GetAsync($"/{Route}/{ApprovalId}", Ct);
        var body = await read.Content.ReadAsStringAsync(Ct);
        read.StatusCode.Should().Be(HttpStatusCode.OK, body);
        var stored = JsonNode.Parse(body)!.AsObject();
        stored[StatusField]!.GetValue<string>().Should().Be(nameof(ContentionApprovalStatus.Approved), "the winner's transition committed");
        stored[ApprovalsField]!.GetValue<int>().Should().Be(1, "the winning transition's stamp ran on the stored row");
    }

    private sealed record Answer(HttpStatusCode StatusCode, string Body);
}
