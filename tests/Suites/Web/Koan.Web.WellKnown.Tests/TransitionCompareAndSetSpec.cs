using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Koan.Core;
using Koan.Core.Capabilities;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Pipeline;
using Koan.Testing.Integration;
using Koan.Web.Controllers;
using Koan.Web.Hooks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Web.WellKnown.Tests;

public enum CasApprovalStatus
{
    Pending,
    Approved
}

public sealed class CasApproval : Entity, IConfiguredEntity
{
    public string Title { get; set; } = "";

    public CasApprovalStatus Status { get; set; } = CasApprovalStatus.Pending;

    public static void Configure() => CasApproval.Lifecycle.States(approval => approval.Status, states => states
        .Initial(CasApprovalStatus.Pending)
        .On(TransitionCompareAndSetSpec.ApproveVerb, from: CasApprovalStatus.Pending, to: CasApprovalStatus.Approved));
}

[Route(TransitionCompareAndSetSpec.Route)]
public sealed class CasApprovalsController : EntityController<CasApproval>;

public sealed class VersionedCasApproval : Entity, IConfiguredEntity
{
    public string Title { get; set; } = "";

    public CasApprovalStatus Status { get; set; } = CasApprovalStatus.Pending;

    [Version]
    public long Version { get; set; }

    public static void Configure() => VersionedCasApproval.Lifecycle.States(approval => approval.Status, states => states
        .Initial(CasApprovalStatus.Pending)
        .On(TransitionCompareAndSetSpec.ApproveVerb, from: CasApprovalStatus.Pending, to: CasApprovalStatus.Approved));
}

[Route(TransitionCompareAndSetSpec.VersionedRoute)]
public sealed class VersionedCasApprovalsController : EntityController<VersionedCasApproval>;

public sealed class ScopedCasApproval : Entity, IConfiguredEntity
{
    public string Title { get; set; } = "";

    public CasApprovalStatus Status { get; set; } = CasApprovalStatus.Pending;

    public static void Configure() => ScopedCasApproval.Lifecycle.States(approval => approval.Status, states => states
        .Initial(CasApprovalStatus.Pending)
        .On(TransitionCompareAndSetSpec.ApproveVerb, from: CasApprovalStatus.Pending, to: CasApprovalStatus.Approved));
}

[Route(TransitionCompareAndSetSpec.ScopedRoute)]
public sealed class ScopedCasApprovalsController : EntityController<ScopedCasApproval>;

/// <summary>
/// DATA-0184 (Decision B): an HTTP transition on a route without a held transaction is one compare-and-set. Twenty
/// callers race <c>POST /{id}/approve</c> on one pending approval served by <c>EntityController&lt;T&gt;</c> over InMemory,
/// which offers conditional replacement but no held transaction. Every caller is held at <c>BeforeSave</c> until all
/// twenty have read the pending row and passed the state check, so each one decides from the same stale read: only the
/// compare-and-set lets exactly one of them commit. One caller is answered 200 and the other nineteen 409 with the word
/// <c>transition</c>.
/// <para>Revert: in <c>EntityEndpointService.Transition</c>, replace the <c>CompareAndSetTransition</c> branch with the
/// unconditional <c>working.Upsert&lt;TEntity, TKey&gt;</c> the held branch uses; all twenty callers then answer 200.</para>
/// </summary>
public sealed class TransitionCompareAndSetSpec
{
    public const string Route = "api/cas-approvals";
    public const string VersionedRoute = "api/versioned-cas-approvals";
    public const string ScopedRoute = "api/scoped-cas-approvals";
    public const string ApproveVerb = "approve";

    private const int CallerCount = 20;
    private const string ApprovalId = "cas-approval";
    private const string Approver = "approver";
    private const string TransitionWord = "transition";
    private const string WordField = "word";
    private const string StatusField = "status";
    private const string VersionField = "version";
    private const string ConcurrencyWord = "concurrency";
    private const string TransitionUnsupportedWord = "web.mutation.transitionUnsupported";
    private const string IfMatchHeader = "If-Match";
    private const string FirstVersionTag = "\"1\"";
    private const string ScopedTitle = "Scoped budget";
    private static readonly TimeSpan GateTimeout = TimeSpan.FromSeconds(15);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Twenty_concurrent_approve_calls_over_InMemory_yield_one_success_and_nineteen_transition_conflicts()
    {
        var gate = new ArrivalGate<CasApproval>(CallerCount, GateTimeout);
        await using var host = await KoanWebTestHost.Start(
            configureServices: services => services.AddSingleton<IModelHook<CasApproval>>(gate),
            ct: Ct);
        using var client = host.AsUser(Approver);

        using (var created = await client.PostAsJsonAsync($"/{Route}", new { id = ApprovalId, title = "Quarterly budget" }, Ct))
            created.StatusCode.Should().Be(HttpStatusCode.OK, await created.Content.ReadAsStringAsync(Ct));

        gate.Arm();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callers = Enumerable.Range(0, CallerCount).Select(async _ =>
        {
            await release.Task.ConfigureAwait(false);
            using var response = await client.PostAsync($"/{Route}/{ApprovalId}/{ApproveVerb}", content: null, Ct).ConfigureAwait(false);
            return (response.StatusCode, Body: await response.Content.ReadAsStringAsync(Ct).ConfigureAwait(false));
        }).ToArray();
        release.SetResult();
        var answers = await Task.WhenAll(callers);

        gate.Arrived.Should().Be(CallerCount, "every caller read the pending row and reached BeforeSave before any of them wrote");
        var summary = string.Join("; ", answers.Select(static answer => $"{(int)answer.StatusCode} {answer.Body}"));
        answers.Where(static answer => answer.StatusCode == HttpStatusCode.OK)
            .Should().ContainSingle($"exactly one caller may approve; answers were: {summary}");
        var conflicts = answers.Where(static answer => answer.StatusCode == HttpStatusCode.Conflict).ToArray();
        conflicts.Should().HaveCount(CallerCount - 1, $"every other caller loses the compare-and-set; answers were: {summary}");
        conflicts.Select(static conflict => JsonNode.Parse(conflict.Body)?[WordField]?.GetValue<string>())
            .Should().OnlyContain(static word => word == TransitionWord, "each loser is refused as a transition conflict");

        using var read = await client.GetAsync($"/{Route}/{ApprovalId}", Ct);
        var body = await read.Content.ReadAsStringAsync(Ct);
        read.StatusCode.Should().Be(HttpStatusCode.OK, body);
        JsonNode.Parse(body)![StatusField]!.GetValue<string>().Should().Be(nameof(CasApprovalStatus.Approved));
    }

    /// <summary>
    /// A <c>[Version]</c> Entity's compare-and-set transition advances the version exactly once: the approve answer and
    /// the stored row both carry the read version plus one.
    /// <para>Revert: in <c>EntityEndpointService.CompareAndSetTransition</c>, drop the
    /// <c>versionToken.SetBoxed(working, NextVersion(...))</c> line; the row is replaced at the read version and both
    /// reads answer 1.</para>
    /// </summary>
    [Fact]
    public async Task A_versioned_transition_advances_the_version_exactly_once()
    {
        await using var host = await KoanWebTestHost.Start(ct: Ct);
        using var client = host.AsUser(Approver);
        const string id = "versioned-once";

        using (var created = await client.PostAsJsonAsync($"/{VersionedRoute}", new { id, title = "Quarterly budget" }, Ct))
        {
            var createdBody = await created.Content.ReadAsStringAsync(Ct);
            created.StatusCode.Should().Be(HttpStatusCode.OK, createdBody);
            JsonNode.Parse(createdBody)![VersionField]!.GetValue<long>().Should().Be(1);
        }

        using (var approved = await client.PostAsync($"/{VersionedRoute}/{id}/{ApproveVerb}", content: null, Ct))
        {
            var approvedBody = await approved.Content.ReadAsStringAsync(Ct);
            approved.StatusCode.Should().Be(HttpStatusCode.OK, approvedBody);
            JsonNode.Parse(approvedBody)![VersionField]!.GetValue<long>().Should().Be(2, "the transition advances the read version once");
        }

        using var read = await client.GetAsync($"/{VersionedRoute}/{id}", Ct);
        var body = await read.Content.ReadAsStringAsync(Ct);
        read.StatusCode.Should().Be(HttpStatusCode.OK, body);
        var stored = JsonNode.Parse(body)!;
        stored[VersionField]!.GetValue<long>().Should().Be(2, "the stored row carries the read version advanced once, not the read version and not two advances");
        stored[StatusField]!.GetValue<string>().Should().Be(nameof(CasApprovalStatus.Approved));
    }

    /// <summary>
    /// Twenty callers who all pin the read version with <c>If-Match</c> race one approve. Exactly one wins; every loser
    /// is answered 412 (<c>concurrency</c>), because the version it pinned has moved.
    /// <para>Revert: in <c>EntityEndpointService.CompareAndSetTransition</c> (and <c>TransitionWithoutCompareAndSet</c>),
    /// drop the <c>EntityLifecycleCancelledException</c> / <c>VersionMoved</c> check before and after a lost
    /// compare-and-set; the nineteen losers then answer 409 <c>transition</c> instead of 412.</para>
    /// </summary>
    [Fact]
    public async Task Twenty_If_Match_approve_calls_on_a_versioned_entity_yield_one_success_and_nineteen_412s()
    {
        var gate = new ArrivalGate<VersionedCasApproval>(CallerCount, GateTimeout);
        await using var host = await KoanWebTestHost.Start(
            configureServices: services => services.AddSingleton<IModelHook<VersionedCasApproval>>(gate),
            ct: Ct);
        using var client = host.AsUser(Approver);
        const string id = "versioned-race";

        using (var created = await client.PostAsJsonAsync($"/{VersionedRoute}", new { id, title = "Quarterly budget" }, Ct))
            created.StatusCode.Should().Be(HttpStatusCode.OK, await created.Content.ReadAsStringAsync(Ct));

        gate.Arm();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callers = Enumerable.Range(0, CallerCount).Select(async _ =>
        {
            await release.Task.ConfigureAwait(false);
            using var approve = new HttpRequestMessage(HttpMethod.Post, $"/{VersionedRoute}/{id}/{ApproveVerb}");
            approve.Headers.TryAddWithoutValidation(IfMatchHeader, FirstVersionTag);
            using var response = await client.SendAsync(approve, Ct).ConfigureAwait(false);
            return (response.StatusCode, Body: await response.Content.ReadAsStringAsync(Ct).ConfigureAwait(false));
        }).ToArray();
        release.SetResult();
        var answers = await Task.WhenAll(callers);

        gate.Arrived.Should().Be(CallerCount, "every caller read version 1 and reached BeforeSave before any of them wrote");
        var summary = string.Join("; ", answers.Select(static answer => $"{(int)answer.StatusCode} {answer.Body}"));
        answers.Where(static answer => answer.StatusCode == HttpStatusCode.OK)
            .Should().ContainSingle($"exactly one caller may approve; answers were: {summary}");
        var refused = answers.Where(static answer => answer.StatusCode == HttpStatusCode.PreconditionFailed).ToArray();
        refused.Should().HaveCount(CallerCount - 1, $"every other caller pinned a version that moved; answers were: {summary}");
        refused.Select(static answer => JsonNode.Parse(answer.Body)?[WordField]?.GetValue<string>())
            .Should().OnlyContain(static word => word == ConcurrencyWord, "each loser is refused as a version precondition");
    }

    /// <summary>
    /// DATA-0184 failure boundary: over HTTP and MCP, a transition that the route can neither compare-and-set nor
    /// serialize under a held transaction refuses with 501 instead of racing through an unconditional upsert. An active
    /// isolation read scope makes InMemory's conditional replace refuse the write, and InMemory holds no transaction, so
    /// the approve answers 501 <c>web.mutation.transitionUnsupported</c> and the stored row stays pending.
    /// <para>Revert: in <c>EntityEndpointService.CompareAndSetTransition</c>, restore the unconditional
    /// <c>working.Upsert&lt;TEntity, TKey&gt;</c> in the <c>catch (NotSupportedException)</c> branch; the approve then
    /// answers 200 and the row is approved.</para>
    /// </summary>
    [Fact]
    public async Task A_read_scoped_transition_without_a_hold_refuses_with_501_instead_of_upserting()
    {
        await using var host = await KoanWebTestHost.Start(
            configureServices: services => services.AddSingleton<IReadFilterContributor>(new ScopedTitleReadContributor()),
            ct: Ct);
        using var client = host.AsUser(Approver);
        const string id = "scoped-approval";

        using (var created = await client.PostAsJsonAsync($"/{ScopedRoute}", new { id, title = ScopedTitle }, Ct))
            created.StatusCode.Should().Be(HttpStatusCode.OK, await created.Content.ReadAsStringAsync(Ct));

        using (var approved = await client.PostAsync($"/{ScopedRoute}/{id}/{ApproveVerb}", content: null, Ct))
        {
            var approvedBody = await approved.Content.ReadAsStringAsync(Ct);
            approved.StatusCode.Should().Be(HttpStatusCode.NotImplemented, approvedBody);
            JsonNode.Parse(approvedBody)![WordField]!.GetValue<string>().Should().Be(TransitionUnsupportedWord);
        }

        using var read = await client.GetAsync($"/{ScopedRoute}/{id}", Ct);
        var body = await read.Content.ReadAsStringAsync(Ct);
        read.StatusCode.Should().Be(HttpStatusCode.OK, body);
        JsonNode.Parse(body)![StatusField]!.GetValue<string>().Should().Be(nameof(CasApprovalStatus.Pending),
            "a refused transition writes nothing");
    }

    /// <summary>An isolation read scope on <see cref="ScopedCasApproval"/> that every row in the spec satisfies.</summary>
    private sealed class ScopedTitleReadContributor : IReadFilterContributor
    {
        public Filter? ReadFilter(Koan.Data.Core.Pipeline.ReadScopeInput input)
            => input.Entity.EntityType == typeof(ScopedCasApproval) ? Filter.Eq(nameof(ScopedCasApproval.Title), ScopedTitle) : null;

        public DataIsolationRequirement RequiredIsolation => DataIsolationRequirement.RowScoped;

        public bool ExcludesFromCache(Type entityType) => entityType == typeof(ScopedCasApproval);
    }

    /// <summary>
    /// Holds each armed <c>BeforeSave</c> until <c>expected</c> callers have arrived, so the race does not depend on
    /// scheduling. The timeout only bounds a broken run; the spec then fails on <see cref="Arrived"/>.
    /// </summary>
    private sealed class ArrivalGate<TEntity>(int expected, TimeSpan timeout) : IModelHook<TEntity>
    {
        private readonly TaskCompletionSource _all = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrived;
        private volatile bool _armed;

        public int Arrived => Volatile.Read(ref _arrived);

        public void Arm() => _armed = true;

        public async Task OnBeforeSave(HookContext<TEntity> ctx, TEntity model)
        {
            if (!_armed) return;
            if (Interlocked.Increment(ref _arrived) >= expected) _all.TrySetResult();
            await Task.WhenAny(_all.Task, Task.Delay(timeout)).ConfigureAwait(false);
        }
    }
}
