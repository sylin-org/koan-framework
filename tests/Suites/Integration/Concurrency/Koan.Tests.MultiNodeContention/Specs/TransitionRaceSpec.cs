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
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Tests.MultiNodeContention.Specs;

public enum ContentionApprovalStatus
{
    Pending,
    Approved
}

/// <summary>
/// An approval that may be granted once. The stamp records that the transition ran on the stored row and which replica's
/// host ran it. Each racer stamps its own copy from 0 to 1, so a lost update would also read 1: exclusivity is proven by
/// the answers (one 200, nineteen 409), not by the counter.
/// </summary>
public class ContentionApproval : Entity, IConfiguredEntity
{
    public string Title { get; set; } = "";

    public ContentionApprovalStatus Status { get; set; } = ContentionApprovalStatus.Pending;

    public int Approvals { get; set; }

    /// <summary>The replica whose host the transition's stamp resolved through <c>AppHost.Current</c>.</summary>
    public string ApprovedBy { get; set; } = "";

    public static void Configure() => ContentionApproval.Lifecycle.States(approval => approval.Status, states => states
        .Initial(ContentionApprovalStatus.Pending)
        .On(TransitionRaceSpec.ApproveVerb,
            from: ContentionApprovalStatus.Pending,
            to: ContentionApprovalStatus.Approved,
            stamp: approval =>
            {
                approval.Approvals++;
                approval.ApprovedBy = ReplicaIdentity.Serving();
            }));
}

[Route(TransitionRaceSpec.Route)]
public class ContentionApprovalsController : EntityController<ContentionApproval>;

/// <summary>
/// Twenty callers race <c>POST /{id}/approve</c> on one pending approval, spread round-robin over four independent
/// <c>KoanWebTestHost</c> replicas (each its own <c>AddKoan()</c> container and <c>TestServer</c>) that share one SQLite
/// WAL file. The transition may commit once across the fleet: exactly one caller is answered 200 and the other nineteen
/// 409 Conflict (the transition no longer applies from the state the winner left), and the stored row is Approved with
/// one approval. Every replica also serves five callers at once, so the single-host race this spec used to prove is a
/// strict subset of this one.
/// <para>
/// The race is only cross-replica if each request runs against the host that received it. WEB-0096 pushes the request's
/// own provider as <c>AppHost.Current</c> from Koan.Web's outermost middleware; without it every TestServer request
/// resolves Entity statics through the process-wide root (whichever replica attached last), and the four "replicas"
/// collapse into one. The stamp records which replica's provider ran the transition, so the stored winner and a
/// sequential approval on every replica name the replica that served them.
/// </para>
/// <para>
/// Reverts: removing the per-request <c>AppHost.PushScope(ctx.RequestServices)</c> middleware from
/// <c>KoanWebStartupFilter.Configure</c> fails <c>Each_replica_runs_the_transitions_it_receives_against_its_own_host</c>
/// (at least three replicas stamp the root replica's name) and, unless the root replica happens to win, the race's
/// <c>ApprovedBy</c> assertion. Writing the transition without a held write or a conditional replace (an unconditional
/// upsert of the prepared copy) lets several racers commit and fails the race's single-200 assertion.
/// </para>
/// </summary>
public sealed class TransitionRaceSpec
{
    public const string Route = "api/contention-approvals";
    public const string ApproveVerb = "approve";

    private const int CallerCount = 20;
    private const string ApprovalId = "approval-race";
    private const string ReplicaApprovalPrefix = "approval-on-";
    private const string Approver = "approver";
    private const string TransitionWord = "transition";
    private const string WordField = "word";
    private const string StatusField = "status";
    private const string ApprovalsField = "approvals";
    private const string ApprovedByField = "approvedBy";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Twenty_approve_calls_across_four_replicas_yield_one_success_and_nineteen_conflicts()
    {
        using var store = SharedSqliteStore.Create();
        await using var fleet = await WebFleet.Start(store);

        using (var created = await fleet.Clients[0].PostAsJsonAsync($"/{Route}", new { id = ApprovalId, title = "Quarterly budget" }, Ct))
            created.StatusCode.Should().Be(HttpStatusCode.OK, await created.Content.ReadAsStringAsync(Ct));

        // Every replica reads the row the first one wrote before the race: the four hosts share the file, and each has
        // made first contact with the table on its own, one after another (cold provisioning is ConcurrentColdStartSpec's
        // proof, not this one's).
        for (var ordinal = 0; ordinal < fleet.Clients.Count; ordinal++)
            (await Read(fleet.Clients[ordinal], ApprovalId))[StatusField]!.GetValue<string>()
                .Should().Be(nameof(ContentionApprovalStatus.Pending), $"replica {ordinal} reads the shared pending row");

        var answers = await Contention.ReleaseTogether(CallerCount, async caller =>
        {
            var replica = caller % fleet.Clients.Count;
            using var response = await fleet.Clients[replica].PostAsync($"/{Route}/{ApprovalId}/{ApproveVerb}", content: null, Ct);
            return new Answer(replica, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
        }, Ct);

        var summary = string.Join("; ", answers.Select(static answer => $"r{answer.Replica} {(int)answer.StatusCode} {answer.Body}"));
        var winner = answers.Where(static answer => answer.StatusCode == HttpStatusCode.OK)
            .Should().ContainSingle($"exactly one caller across the fleet may approve; answers were: {summary}").Which;
        var conflicts = answers.Where(static answer => answer.StatusCode == HttpStatusCode.Conflict).ToArray();
        conflicts.Should().HaveCount(CallerCount - 1, $"every other caller is refused as a conflict; answers were: {summary}");
        conflicts.Select(static conflict => JsonNode.Parse(conflict.Body)?[WordField]?.GetValue<string>())
            .Should().OnlyContain(static word => word == TransitionWord, "each refusal says the transition no longer applies");

        // Every replica reads the same committed outcome from the shared file.
        for (var ordinal = 0; ordinal < fleet.Clients.Count; ordinal++)
        {
            var stored = await Read(fleet.Clients[ordinal], ApprovalId);
            stored[StatusField]!.GetValue<string>().Should().Be(nameof(ContentionApprovalStatus.Approved), "the winner's transition committed");
            stored[ApprovalsField]!.GetValue<int>().Should().Be(1, "exactly one transition was stamped on the stored row");
            stored[ApprovedByField]!.GetValue<string>().Should().Be(ReplicaSettings.ReplicaName(winner.Replica),
                "the winning transition ran against the host of the replica that received it");
        }
    }

    [Fact]
    public async Task Each_replica_runs_the_transitions_it_receives_against_its_own_host()
    {
        using var store = SharedSqliteStore.Create();
        await using var fleet = await WebFleet.Start(store);

        for (var ordinal = 0; ordinal < fleet.Clients.Count; ordinal++)
        {
            var client = fleet.Clients[ordinal];
            var id = ReplicaApprovalPrefix + ReplicaSettings.ReplicaName(ordinal);
            using (var created = await client.PostAsJsonAsync($"/{Route}", new { id, title = "Per-replica approval" }, Ct))
                created.StatusCode.Should().Be(HttpStatusCode.OK, await created.Content.ReadAsStringAsync(Ct));
            using (var approved = await client.PostAsync($"/{Route}/{id}/{ApproveVerb}", content: null, Ct))
                approved.StatusCode.Should().Be(HttpStatusCode.OK, await approved.Content.ReadAsStringAsync(Ct));

            var stored = await Read(client, id);
            stored[ApprovedByField]!.GetValue<string>().Should().Be(ReplicaSettings.ReplicaName(ordinal),
                "a request resolves Entity statics through the host that received it, not the process-wide root (WEB-0096)");
        }
    }

    private static async Task<JsonObject> Read(HttpClient client, string id)
    {
        using var read = await client.GetAsync($"/{Route}/{id}", Ct);
        var body = await read.Content.ReadAsStringAsync(Ct);
        read.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return JsonNode.Parse(body)!.AsObject();
    }

    private sealed record Answer(int Replica, HttpStatusCode StatusCode, string Body);

    /// <summary>Four web replicas over one shared SQLite file, each with an authenticated client of its own.</summary>
    private sealed class WebFleet : IAsyncDisposable
    {
        private readonly List<KoanWebTestHost> _hosts = [];
        private readonly List<HttpClient> _clients = [];

        public IReadOnlyList<HttpClient> Clients => _clients;

        public static async Task<WebFleet> Start(SharedSqliteStore store)
        {
            var fleet = new WebFleet();
            try
            {
                for (var ordinal = 0; ordinal < ReplicaSettings.ReplicaCount; ordinal++)
                {
                    var identity = new ReplicaIdentity(ReplicaSettings.ReplicaName(ordinal));
                    var host = await KoanWebTestHost.Start(
                        configureServices: services =>
                        {
                            services.AddSingleton(identity);
                            SharedSqliteStore.DriveJobsExplicitly(services);
                        },
                        settings: store.Settings(),
                        ct: Ct);
                    fleet._hosts.Add(host);
                    fleet._clients.Add(host.AsUser(Approver));
                }

                return fleet;
            }
            catch
            {
                await fleet.DisposeAsync();
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var client in _clients) client.Dispose();
            // Each start pushed its host's scope onto this flow; unwind them in reverse so every restore is the one it
            // replaced.
            for (var i = _hosts.Count - 1; i >= 0; i--) await _hosts[i].DisposeAsync();
            _hosts.Clear();
            _clients.Clear();
        }
    }
}
