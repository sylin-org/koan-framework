using Koan.Data.Core;
using System.Collections.Concurrent;
using Koan.Data.Core.Model;
using Koan.Jobs;

namespace Koan.Jobs.TestKit;

/// <summary>Action/stage tokens for the test pipeline.</summary>
public static class Stage
{
    public const string Fetch = nameof(Fetch);
    public const string Parse = nameof(Parse);
    public const string Mint = nameof(Mint);
    public const string Publish = nameof(Publish);
    public const string PrepareToFetch = nameof(PrepareToFetch);
}

/// <summary>
/// What a test job observed and the switches a spec set for it, owned by the test flow that reset it. A spec that
/// calls a job's <c>Reset()</c> sees only the runs its own flow drove (the hosts it started and the drains it called
/// carry the flow), so specs in parallel classes never read each other's counts. A flow that never reset shares one
/// unowned instance.
/// </summary>
public sealed class FlowState<T> where T : class, new()
{
    private readonly AsyncLocal<T?> _flow = new();
    private readonly T _unowned = new();

    public T Value => _flow.Value ?? _unowned;

    public void Reset() => _flow.Value = new T();
}

/// <summary>Single-action job: ignores ctx.Action, mutates the work-item.</summary>
public sealed class GreetJob : Entity, IKoanJob<GreetJob>
{
    public string Name { get; set; } = "";
    public string? Greeting { get; set; }
    private sealed class State { public int Executions; public string? LastGateKey; }
    private static readonly FlowState<State> Flow = new();
    public static int Executions => Volatile.Read(ref Flow.Value.Executions);
    public static string? LastGateKey => Flow.Value.LastGateKey;

    public static Task Execute(GreetJob job, JobContext ctx, CancellationToken ct)
    {
        var state = Flow.Value;
        Interlocked.Increment(ref state.Executions);
        state.LastGateKey = ctx.State.GateKey;
        job.Greeting = $"Hello, {job.Name}";
        return Task.CompletedTask;
    }

    public static void Reset() => Flow.Reset();
}

/// <summary>Reports one durable progress value so settlement cannot erase the observer-visible update.</summary>
public sealed class ProgressJob : Entity, IKoanJob<ProgressJob>
{
    public static Task Execute(ProgressJob job, JobContext ctx, CancellationToken ct)
        => ctx.Progress(0.75, "three quarters");
}

/// <summary>Multi-action linear pipeline (declared chain). Carries saga state across stages.</summary>
[JobChain(Stage.Fetch, Stage.Parse, Stage.Mint, Stage.Publish)]
public sealed class Pipeline : Entity, IKoanJob<Pipeline>
{
    public string? Fetched { get; set; }
    public string? Parsed { get; set; }
    public bool Minted { get; set; }
    public bool Published { get; set; }
    public List<string> Trail { get; set; } = new();

    public static Task Execute(Pipeline job, JobContext ctx, CancellationToken ct)
    {
        job.Trail.Add(ctx.Action);
        switch (ctx.Action)
        {
            case Stage.Fetch: job.Fetched = "raw"; break;
            case Stage.Parse: job.Parsed = (job.Fetched ?? "") + "-parsed"; break;
            case Stage.Mint: job.Minted = true; break;
            case Stage.Publish: job.Published = true; break;
        }
        return Task.CompletedTask;
    }
}

/// <summary>Fails until its attempt count reaches <see cref="SucceedAtAttempt"/> (retry/backoff/poison testing).</summary>
[JobAction(Action, MaxAttempts = 3)]
public sealed class FlakyJob : Entity, IKoanJob<FlakyJob>
{
    public const string Action = "work";
    private sealed class State { public int Executions; public int SucceedAtAttempt = 1; }
    private static readonly FlowState<State> Flow = new();
    public static int Executions => Volatile.Read(ref Flow.Value.Executions);
    public static int SucceedAtAttempt { get => Flow.Value.SucceedAtAttempt; set => Flow.Value.SucceedAtAttempt = value; }

    public static Task Execute(FlakyJob job, JobContext ctx, CancellationToken ct)
    {
        var state = Flow.Value;
        Interlocked.Increment(ref state.Executions);
        if (ctx.State.Attempt < state.SucceedAtAttempt) throw new InvalidOperationException("transient boom");
        return Task.CompletedTask;
    }

    public static void Reset() => Flow.Reset();
}

/// <summary>Cooperatively reschedules until it has been deferred <see cref="RescheduleUntil"/> times.</summary>
public sealed class RescheduleJob : Entity, IKoanJob<RescheduleJob>
{
    private sealed class State { public int Executions; public int RescheduleUntil = 2; }
    private static readonly FlowState<State> Flow = new();
    public static int Executions => Volatile.Read(ref Flow.Value.Executions);
    public static int RescheduleUntil { get => Flow.Value.RescheduleUntil; set => Flow.Value.RescheduleUntil = value; }

    public static Task Execute(RescheduleJob job, JobContext ctx, CancellationToken ct)
    {
        var state = Flow.Value;
        Interlocked.Increment(ref state.Executions);
        if (ctx.State.Reschedules < state.RescheduleUntil) ctx.Reschedule(TimeSpan.FromMinutes(5));
        return Task.CompletedTask;
    }

    public static void Reset() => Flow.Reset();
}

/// <summary>Asks to run again later on its first run (JOBS-0011), by <c>Reschedule</c>, or by <c>Backoff</c> while
/// <see cref="BacksOff"/>: it counts the run on the reference it was given, unless <see cref="Unchanged"/>, where another
/// writer changes <see cref="Note"/> while it runs instead. <see cref="RunsSeen"/> holds what each run loaded.</summary>
public sealed class KeepingJob : Entity, IKoanJob<KeepingJob>
{
    public const string WrittenMeanwhile = "written by another writer while the job ran";
    public int Runs { get; set; }
    public string Note { get; set; } = "";
    private sealed class State { public bool BacksOff; public bool Unchanged; public readonly ConcurrentQueue<int> RunsSeen = new(); }
    private static readonly FlowState<State> Flow = new();
    public static bool BacksOff { get => Flow.Value.BacksOff; set => Flow.Value.BacksOff = value; }
    public static bool Unchanged { get => Flow.Value.Unchanged; set => Flow.Value.Unchanged = value; }
    public static ConcurrentQueue<int> RunsSeen => Flow.Value.RunsSeen;

    public static async Task Execute(KeepingJob job, JobContext ctx, CancellationToken ct)
    {
        var state = Flow.Value;
        state.RunsSeen.Enqueue(job.Runs);
        if (ctx.State.Reschedules > 0) return;
        if (state.Unchanged)
        {
            var other = await KeepingJob.Get(job.Id, ct);
            other!.Note = WrittenMeanwhile;
            await KeepingJob.Upsert(other, ct);
        }
        else job.Runs++;

        if (state.BacksOff) ctx.Backoff(TimeSpan.FromMinutes(5));
        else ctx.Reschedule(TimeSpan.FromMinutes(5));
    }

    public static void Reset() => Flow.Reset();
}

/// <summary>Contends for a shared host gate; on the first run it "gets a 429" and backs the whole host off.</summary>
[JobGate(nameof(Host))]
public sealed class GatedJob : Entity, IKoanJob<GatedJob>
{
    public string Host { get; set; } = "api";
    private sealed class State
    {
        public int Executions;
        public bool Trip429;
        public string? OverrideKey;
        public readonly ConcurrentQueue<(string WorkId, string GateKey)> ClaimedGates = new();
    }
    private static readonly FlowState<State> Flow = new();
    public static int Executions => Volatile.Read(ref Flow.Value.Executions);
    public static bool Trip429 { get => Flow.Value.Trip429; set => Flow.Value.Trip429 = value; }

    /// <summary>Per-execution observations of ctx.State read AFTER the control verbs ran, keyed by work item (AE-18).</summary>
    public static ConcurrentQueue<(string WorkId, string GateKey)> ClaimedGates => Flow.Value.ClaimedGates;

    /// <summary>When set, the 429 backoff overrides the gate key with this explicit key.</summary>
    public static string? OverrideKey { get => Flow.Value.OverrideKey; set => Flow.Value.OverrideKey = value; }

    public static Task Execute(GatedJob job, JobContext ctx, CancellationToken ct)
    {
        var state = Flow.Value;
        Interlocked.Increment(ref state.Executions);
        if (state.Trip429)
        {
            state.Trip429 = false;
            ctx.Backoff(TimeSpan.FromMinutes(5), state.OverrideKey);
        }
        // Read after the verb: the snapshot is unchanged even when this execution backed off.
        state.ClaimedGates.Enqueue((job.Id, ctx.State.GateKey ?? ""));
        return Task.CompletedTask;
    }

    public static void Reset() => Flow.Reset();
}

/// <summary>Coalesces concurrent/duplicate submits by a declared key.</summary>
[JobIdempotent(nameof(Key))]
public sealed class DedupeJob : Entity, IKoanJob<DedupeJob>
{
    public string Key { get; set; } = "";
    public string Note { get; set; } = "";
    private sealed class State { public int Executions; }
    private static readonly FlowState<State> Flow = new();
    public static int Executions => Volatile.Read(ref Flow.Value.Executions);

    public static Task Execute(DedupeJob job, JobContext ctx, CancellationToken ct)
    {
        Interlocked.Increment(ref Flow.Value.Executions);
        return Task.CompletedTask;
    }

    public static void Reset() => Flow.Reset();
}

/// <summary>Lane-capped job that records peak observed concurrency.</summary>
[JobAction(Action, Lane = "slow", MaxConcurrency = 2)]
public sealed class SlowJob : Entity, IKoanJob<SlowJob>
{
    public const string Action = "slow";
    public static readonly TimeSpan Hold = TimeSpan.FromMilliseconds(40);
    private sealed class State { public int Current; public int Peak; }
    private static readonly FlowState<State> Flow = new();
    public static int Current => Volatile.Read(ref Flow.Value.Current);
    public static int Peak => Volatile.Read(ref Flow.Value.Peak);

    public static async Task Execute(SlowJob job, JobContext ctx, CancellationToken ct)
    {
        var state = Flow.Value;
        Probe.Max(ref state.Peak, Interlocked.Increment(ref state.Current));
        try { await Task.Delay(Hold, ct); }
        finally { Interlocked.Decrement(ref state.Current); }
    }

    public static void Reset() => Flow.Reset();
}

/// <summary>Cancellation/timeout: optionally waits forever on the token.</summary>
[JobAction(Action, Timeout = "00:00:30", MaxAttempts = 1)]
public sealed class WaitJob : Entity, IKoanJob<WaitJob>
{
    public const string Action = "wait";
    private sealed class State { public int Executions; public int Cancellations; }
    private static readonly FlowState<State> Flow = new();
    public static int Executions => Volatile.Read(ref Flow.Value.Executions);
    public static int Cancellations => Volatile.Read(ref Flow.Value.Cancellations);

    public static async Task Execute(WaitJob job, JobContext ctx, CancellationToken ct)
    {
        var state = Flow.Value;
        Interlocked.Increment(ref state.Executions);
        try { await Task.Delay(Timeout.InfiniteTimeSpan, ct); }
        catch (OperationCanceledException) { Interlocked.Increment(ref state.Cancellations); throw; }
    }

    public static void Reset() => Flow.Reset();
}

/// <summary>Holds its handler until the spec releases it: a job that outlives the roster death timeout (JOBS-0010).</summary>
public sealed class HeldJob : Entity, IKoanJob<HeldJob>
{
    private sealed class State
    {
        public int Executions;
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private static readonly FlowState<State> Flow = new();
    public static int Executions => Volatile.Read(ref Flow.Value.Executions);

    public static async Task Execute(HeldJob job, JobContext ctx, CancellationToken ct)
    {
        var state = Flow.Value;
        Interlocked.Increment(ref state.Executions);
        await state.Release.Task.WaitAsync(ct);
    }

    public static void Release() => Flow.Value.Release.TrySetResult();

    public static void Reset() => Flow.Reset();
}

/// <summary>Chain steps for the on-failure fixtures.</summary>
public static class Step
{
    public const string One = "one";
    public const string Two = "two";
}

/// <summary>Chain job that can stop or branch from its first step.</summary>
[JobChain("a", "b", "c")]
public sealed class BranchJob : Entity, IKoanJob<BranchJob>
{
    public List<string> Trail { get; set; } = new();
    private sealed class State { public string Mode = "chain"; }
    private static readonly FlowState<State> Flow = new();
    public static string Mode { get => Flow.Value.Mode; set => Flow.Value.Mode = value; }

    public static Task Execute(BranchJob job, JobContext ctx, CancellationToken ct)
    {
        job.Trail.Add(ctx.Action);
        if (ctx.Action == "a")
        {
            var mode = Mode;
            if (mode == "stop") ctx.StopChain();
            else if (mode == "branch") ctx.ContinueWith("z");
        }
        return Task.CompletedTask;
    }

    public static void Reset() => Flow.Reset();
}

/// <summary>First step always fails; <c>OnFailure=Continue</c> means the chain still advances to step two.</summary>
[JobChain(Step.One, Step.Two)]
[JobAction(Step.One, MaxAttempts = 1, OnFailure = OnFailure.Continue)]
public sealed class ContinueChain : Entity, IKoanJob<ContinueChain>
{
    public bool TwoRan { get; set; }

    public static Task Execute(ContinueChain job, JobContext ctx, CancellationToken ct)
    {
        if (ctx.Action == Step.One) throw new InvalidOperationException("step one fails");
        job.TwoRan = true;
        return Task.CompletedTask;
    }
}

/// <summary>First step always fails; default <c>OnFailure=Abort</c> means step two never runs.</summary>
[JobChain(Step.One, Step.Two)]
[JobAction(Step.One, MaxAttempts = 1)]
public sealed class AbortChain : Entity, IKoanJob<AbortChain>
{
    public bool TwoRan { get; set; }

    public static Task Execute(AbortChain job, JobContext ctx, CancellationToken ct)
    {
        if (ctx.Action == Step.One) throw new InvalidOperationException("step one fails");
        job.TwoRan = true;
        return Task.CompletedTask;
    }
}

/// <summary>Type-level trigger target: records the action it ran (no caller instance — runs against a singleton).</summary>
public sealed class TickJob : Entity, IKoanJob<TickJob>
{
    private sealed class State { public int Executions; public string? LastAction; }
    private static readonly FlowState<State> Flow = new();
    public static int Executions => Volatile.Read(ref Flow.Value.Executions);
    public static string? LastAction => Flow.Value.LastAction;

    public static Task Execute(TickJob job, JobContext ctx, CancellationToken ct)
    {
        var state = Flow.Value;
        Interlocked.Increment(ref state.Executions);
        state.LastAction = ctx.Action;
        return Task.CompletedTask;
    }

    public static void Reset() => Flow.Reset();
}

/// <summary>Idempotent singleton sweep: overlapping type-level triggers coalesce onto one in-flight tick.</summary>
[JobIdempotent(nameof(Key))]
public sealed class SweepTick : Entity, IKoanJob<SweepTick>
{
    public string Key => "sweep-singleton";
    private sealed class State { public int Executions; }
    private static readonly FlowState<State> Flow = new();
    public static int Executions => Volatile.Read(ref Flow.Value.Executions);

    public static Task Execute(SweepTick job, JobContext ctx, CancellationToken ct)
    {
        Interlocked.Increment(ref Flow.Value.Executions);
        return Task.CompletedTask;
    }

    public static void Reset() => Flow.Reset();
}

/// <summary>Interval-scheduled reconcile: the scheduler submits a fresh job on its cadence.</summary>
[JobAction(Stage.PrepareToFetch, Schedule = "00:10:00")]
public sealed class Reconciled : Entity, IKoanJob<Reconciled>
{
    private sealed class State { public int Executions; }
    private static readonly FlowState<State> Flow = new();
    public static int Executions => Volatile.Read(ref Flow.Value.Executions);

    public static Task Execute(Reconciled job, JobContext ctx, CancellationToken ct)
    {
        Interlocked.Increment(ref Flow.Value.Executions);
        return Task.CompletedTask;
    }

    public static void Reset() => Flow.Reset();
}

/// <summary>A <c>@boot</c> action — submitted once at startup.</summary>
[JobAction("init", Schedule = "@boot")]
public sealed class BootOnce : Entity, IKoanJob<BootOnce>
{
    private sealed class State { public int Executions; }
    private static readonly FlowState<State> Flow = new();
    public static int Executions => Volatile.Read(ref Flow.Value.Executions);

    public static Task Execute(BootOnce job, JobContext ctx, CancellationToken ct)
    {
        Interlocked.Increment(ref Flow.Value.Executions);
        return Task.CompletedTask;
    }

    public static void Reset() => Flow.Reset();
}

/// <summary>A <c>@continuous</c> action — submitted on every scheduler tick.</summary>
[JobAction("beat", Schedule = "@continuous")]
public sealed class Heartbeat : Entity, IKoanJob<Heartbeat>
{
    private sealed class State { public int Executions; }
    private static readonly FlowState<State> Flow = new();
    public static int Executions => Volatile.Read(ref Flow.Value.Executions);

    public static Task Execute(Heartbeat job, JobContext ctx, CancellationToken ct)
    {
        Interlocked.Increment(ref Flow.Value.Executions);
        return Task.CompletedTask;
    }

    public static void Reset() => Flow.Reset();
}

/// <summary>A cron action — daily at 02:00 UTC.</summary>
[JobAction("nightly", Schedule = "0 2 * * *")]
public sealed class NightlyJob : Entity, IKoanJob<NightlyJob>
{
    private sealed class State { public int Executions; }
    private static readonly FlowState<State> Flow = new();
    public static int Executions => Volatile.Read(ref Flow.Value.Executions);

    public static Task Execute(NightlyJob job, JobContext ctx, CancellationToken ct)
    {
        Interlocked.Increment(ref Flow.Value.Executions);
        return Task.CompletedTask;
    }

    public static void Reset() => Flow.Reset();
}

/// <summary>Upstream pipeline lane (JOBS-0008 fairness specs): declares Lane="crawl" so the durable tier enumerates it.</summary>
[JobAction(Crawl, Lane = "crawl")]
public sealed class CrawlJob : Entity, IKoanJob<CrawlJob>
{
    public const string Crawl = nameof(Crawl);
    private sealed class State { public int Executions; }
    private static readonly FlowState<State> Flow = new();
    public static int Executions => Volatile.Read(ref Flow.Value.Executions);
    public static Task Execute(CrawlJob job, JobContext ctx, CancellationToken ct)
    { Interlocked.Increment(ref Flow.Value.Executions); return Task.CompletedTask; }
    public static void Reset() => Flow.Reset();
}

/// <summary>Downstream pipeline lane (JOBS-0008 fairness specs): declares Lane="translation".</summary>
[JobAction(Translate, Lane = "translation")]
public sealed class TranslationJob : Entity, IKoanJob<TranslationJob>
{
    public const string Translate = nameof(Translate);
    private sealed class State { public int Executions; }
    private static readonly FlowState<State> Flow = new();
    public static int Executions => Volatile.Read(ref Flow.Value.Executions);
    public static Task Execute(TranslationJob job, JobContext ctx, CancellationToken ct)
    { Interlocked.Increment(ref Flow.Value.Executions); return Task.CompletedTask; }
    public static void Reset() => Flow.Reset();
}

internal static class Probe
{
    public static void Max(ref int target, int value)
    {
        int seen;
        do { seen = target; if (value <= seen) return; }
        while (Interlocked.CompareExchange(ref target, value, seen) != seen);
    }
}

/// <summary>Two-stage chain where step "a" can be held open by the test, ignoring the cancellation token, to
/// simulate a cancel landing in the settle window after the handler has already returned successfully.</summary>
[JobChain("a", "b")]
public sealed class ChainCancelRaceJob : Entity, IKoanJob<ChainCancelRaceJob>
{
    public bool StepBRan { get; set; }
    private sealed class State { public int StepAExecutions; public TaskCompletionSource? Unblock; }
    private static readonly FlowState<State> Flow = new();
    public static int StepAExecutions => Volatile.Read(ref Flow.Value.StepAExecutions);
    public static TaskCompletionSource? Unblock { get => Flow.Value.Unblock; set => Flow.Value.Unblock = value; }

    public static async Task Execute(ChainCancelRaceJob job, JobContext ctx, CancellationToken ct)
    {
        if (ctx.Action == "a")
        {
            var state = Flow.Value;
            Interlocked.Increment(ref state.StepAExecutions);
            // Deliberately ignore ct: the handler completes normally even when the linked token is cancelled,
            // reproducing the settle-time window where the cancel marker is set AFTER Execute returns.
            if (state.Unblock is not null) await state.Unblock.Task;
        }
        else job.StepBRan = true;
    }

    public static void Reset() => Flow.Reset();
}

/// <summary>Conditional auto-save footgun (§17.1): the handler edits a SECOND copy and saves it, never touching
/// the passed reference. Naive always-save would clobber this with the unmutated reference.</summary>
public sealed class SelfSaveJob : Entity, IKoanJob<SelfSaveJob>
{
    public const string Written = "handler-wrote-this";
    public string Result { get; set; } = "";

    public static async Task Execute(SelfSaveJob job, JobContext ctx, CancellationToken ct)
    {
        var fresh = await SelfSaveJob.Get(job.Id, ct);
        fresh!.Result = Written;
        await SelfSaveJob.Upsert(fresh, ct);
        // job.Result stays "" — the framework must NOT auto-save over fresh's write.
    }
}

/// <summary>Another writer changes <see cref="Note"/> while the handler runs and the handler changes
/// <see cref="Result"/> on the reference it was given (JOBS-0010): settle must keep both.</summary>
public sealed class MergeJob : Entity, IKoanJob<MergeJob>
{
    public const string WrittenMeanwhile = "written by another writer while the job ran";
    public const string Done = "done";
    public string Note { get; set; } = "";
    public string Result { get; set; } = "";

    public static async Task Execute(MergeJob job, JobContext ctx, CancellationToken ct)
    {
        var other = await MergeJob.Get(job.Id, ct);
        other!.Note = WrittenMeanwhile;
        await MergeJob.Upsert(other, ct);
        job.Result = Done;
    }
}

/// <summary>State behind a non-public setter, changed through a domain method — persisted by Koan Data, so a settle must
/// write it back and detect a concurrent change to it (JOBS-0010).</summary>
public sealed class StateJob : Entity, IKoanJob<StateJob>
{
    private sealed class Observed { public int Executions; public bool ConflictOnFirstRun; }
    private static readonly FlowState<Observed> Flow = new();
    public static int Executions => Volatile.Read(ref Flow.Value.Executions);
    public static bool ConflictOnFirstRun { get => Flow.Value.ConflictOnFirstRun; set => Flow.Value.ConflictOnFirstRun = value; }
    public string State { get; private set; } = "new";

    public void Mark(string state) => State = state;

    public static async Task Execute(StateJob job, JobContext ctx, CancellationToken ct)
    {
        var observed = Flow.Value;
        if (Interlocked.Increment(ref observed.Executions) == 1 && observed.ConflictOnFirstRun)
        {
            var other = await StateJob.Get(job.Id, ct);
            other!.Mark("theirs");
            await StateJob.Upsert(other, ct);
        }
        job.Mark("done");
    }

    public static void Reset() => Flow.Reset();
}

public enum ReceiptKind { Local, Remote }

/// <summary>An immutable nested record with a list, a duration, a time and an enum — the shape of a typical receipt.</summary>
public sealed record JobReceipt
{
    public required ReceiptKind Kind { get; init; }
    public required IReadOnlyList<string> Lines { get; init; }
    public required TimeSpan Took { get; init; }
    public required DateTimeOffset At { get; init; }
}

/// <summary>A work item whose handler fills a nested record that starts null (JOBS-0010): settle writes it back on every
/// tier.</summary>
public sealed class ReceiptJob : Entity, IKoanJob<ReceiptJob>
{
    public ReceiptKind Kind { get; set; }
    public int Quantity { get; set; }
    public JobReceipt? Receipt { get; set; }

    public static Task Execute(ReceiptJob job, JobContext ctx, CancellationToken ct)
    {
        job.Receipt = new JobReceipt { Kind = job.Kind, Lines = ["a", "b"], Took = TimeSpan.FromSeconds(1), At = DateTimeOffset.UnixEpoch };
        return Task.CompletedTask;
    }
}

/// <summary>A keyed job whose first run waits for the test to release it and then defers (JOBS-0010): a cancellation can
/// land on its running row before the deferral is written.</summary>
[JobIdempotent(nameof(Key))]
public sealed class HeldThenDeferredJob : Entity, IKoanJob<HeldThenDeferredJob>
{
    public static readonly TimeSpan Deferral = TimeSpan.FromMinutes(5);
    private sealed class State
    {
        public int Executions;
        public readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private static readonly FlowState<State> Flow = new();
    public static int Executions => Volatile.Read(ref Flow.Value.Executions);
    public static TaskCompletionSource Entered => Flow.Value.Entered;
    public static TaskCompletionSource Release => Flow.Value.Release;
    public string Key { get; set; } = "";

    public static async Task Execute(HeldThenDeferredJob job, JobContext ctx, CancellationToken ct)
    {
        var state = Flow.Value;
        if (Interlocked.Increment(ref state.Executions) != 1) return;
        state.Entered.TrySetResult();
        await state.Release.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
        ctx.Reschedule(Deferral);
    }

    public static void Reset() => Flow.Reset();
}

/// <summary>An idempotent job that defers its first run by five minutes (JOBS-0006, JOBS-0010).</summary>
[JobIdempotent(nameof(Key))]
public sealed class DeferringJob : Entity, IKoanJob<DeferringJob>
{
    public static readonly TimeSpan Deferral = TimeSpan.FromMinutes(5);
    private sealed class State { public int Executions; }
    private static readonly FlowState<State> Flow = new();
    public static int Executions => Volatile.Read(ref Flow.Value.Executions);
    public string Key { get; set; } = "";

    public static Task Execute(DeferringJob job, JobContext ctx, CancellationToken ct)
    {
        if (Interlocked.Increment(ref Flow.Value.Executions) == 1) ctx.Reschedule(Deferral);
        return Task.CompletedTask;
    }

    public static void Reset() => Flow.Reset();
}

/// <summary>Two actions on one entity, each in its own lane (so only per-entity serialization can hold them
/// apart). Records peak concurrency to prove exclusivity is the default (§17.2).</summary>
public sealed class ExclusiveJob : Entity, IKoanJob<ExclusiveJob>
{
    public const string ActionA = "a";
    public const string ActionB = "b";
    private sealed class State { public int Current; public int Peak; }
    private static readonly FlowState<State> Flow = new();
    public static int Current => Volatile.Read(ref Flow.Value.Current);
    public static int Peak => Volatile.Read(ref Flow.Value.Peak);

    public static async Task Execute(ExclusiveJob job, JobContext ctx, CancellationToken ct)
    {
        var state = Flow.Value;
        Probe.Max(ref state.Peak, Interlocked.Increment(ref state.Current));
        try { await Task.Delay(TimeSpan.FromMilliseconds(60), ct); }
        finally { Interlocked.Decrement(ref state.Current); }
    }

    public static void Reset() => Flow.Reset();
}

/// <summary>
/// Default per-entity serialization like <see cref="ExclusiveJob"/>, but each run waits (bounded) until a second run is in
/// flight, so "these two may overlap" is observed by construction rather than by two short delays happening to coincide.
/// If the runs are serialized, the first one waits out the bound alone and <see cref="Peak"/> stays 1.
/// </summary>
public sealed class RendezvousJob : Entity, IKoanJob<RendezvousJob>
{
    public const string ActionA = "a";
    private sealed class State
    {
        public int Current;
        public int Peak;
        public readonly TaskCompletionSource Paired = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private static readonly FlowState<State> Flow = new();
    public static int Peak => Volatile.Read(ref Flow.Value.Peak);

    public static async Task Execute(RendezvousJob job, JobContext ctx, CancellationToken ct)
    {
        var state = Flow.Value;
        var current = Interlocked.Increment(ref state.Current);
        Probe.Max(ref state.Peak, current);
        if (current >= 2) state.Paired.TrySetResult();
        try { await state.Paired.Task.WaitAsync(TimeSpan.FromSeconds(5), ct).ContinueWith(static _ => { }, TaskScheduler.Default); }
        finally { Interlocked.Decrement(ref state.Current); }
    }

    public static void Reset() => Flow.Reset();
}

/// <summary>Same shape as <see cref="ExclusiveJob"/> but opts out of per-entity serialization via [ParallelSafe].</summary>
[ParallelSafe]
public sealed class ParallelJob : Entity, IKoanJob<ParallelJob>
{
    public const string ActionA = "a";
    public const string ActionB = "b";
    private sealed class State { public int Current; public int Peak; }
    private static readonly FlowState<State> Flow = new();
    public static int Current => Volatile.Read(ref Flow.Value.Current);
    public static int Peak => Volatile.Read(ref Flow.Value.Peak);

    public static async Task Execute(ParallelJob job, JobContext ctx, CancellationToken ct)
    {
        var state = Flow.Value;
        Probe.Max(ref state.Peak, Interlocked.Increment(ref state.Current));
        try
        {
            // Each action holds until the other is running, so two actions that may overlap do overlap however loaded
            // the runner is; serialized, the wait runs out and the peak stays at one.
            var until = Environment.TickCount64 + 5_000;
            while (Volatile.Read(ref state.Current) < 2 && Environment.TickCount64 < until)
                await Task.Delay(5, ct);
            await Task.Delay(TimeSpan.FromMilliseconds(20), ct);
        }
        finally { Interlocked.Decrement(ref state.Current); }
    }

    public static void Reset() => Flow.Reset();
}

/// <summary>A related entity carrying the gate identity (the host) the work-item itself does not declare.</summary>
public sealed class RemoteTarget : Entity
{
    public string Host { get; set; } = "";
}

/// <summary>Runtime-resolved gate key (§18): the host isn't on the work-item — the resolver loads the related
/// <see cref="RemoteTarget"/> at submit. One host's 503 (<c>ctx.Backoff</c>) defers only same-host siblings.</summary>
[JobGate(nameof(ResolveHostGate))]
public sealed class RemoteFetch : Entity, IKoanJob<RemoteFetch>
{
    public const string Refresh = nameof(Refresh);
    public string TargetId { get; set; } = "";
    private sealed class State { public readonly ConcurrentBag<string> Ran = new(); public int Executed; public string? Throttled; }
    private static readonly FlowState<State> Flow = new();
    public static ConcurrentBag<string> Ran => Flow.Value.Ran;
    public static int Executed => Volatile.Read(ref Flow.Value.Executed);
    /// <summary>The host that currently returns 503 (set by the test).</summary>
    public static string? Throttled { get => Flow.Value.Throttled; set => Flow.Value.Throttled = value; }

    public async Task<string?> ResolveHostGate(IServiceProvider sp, CancellationToken ct)
    {
        var target = await RemoteTarget.Get(TargetId, ct);   // async, off-entity resolution
        return target is null ? null : $"host:{target.Host}";
    }

    public static async Task Execute(RemoteFetch job, JobContext ctx, CancellationToken ct)
    {
        var state = Flow.Value;
        Interlocked.Increment(ref state.Executed);
        var target = await RemoteTarget.Get(job.TargetId, ct);
        if (target is not null && target.Host == state.Throttled)
        {
            ctx.Backoff(TimeSpan.FromMinutes(10));   // 503 → back off the resolved host pool (default key = resolved GateKey)
            return;
        }
        state.Ran.Add(job.Id);
    }

    public static void Reset() => Flow.Reset();
}

/// <summary>Submission-only probe whose gate resolver can fail inside the Jobs acceptance boundary.</summary>
[JobGate(nameof(ResolveGate))]
public sealed class SubmissionGateJob : Entity, IKoanJob<SubmissionGateJob>
{
    public bool Reject { get; set; }

    public Task<string?> ResolveGate(IServiceProvider services, CancellationToken ct)
        => Reject
            ? Task.FromException<string?>(new InvalidOperationException("acceptance failed deliberately"))
            : Task.FromResult<string?>("submission-probe");

    public static Task Execute(SubmissionGateJob job, JobContext ctx, CancellationToken ct)
        => Task.CompletedTask;
}

/// <summary>Dispatch-time pool job (JOBS-0007): claims a slot from the registered <see cref="TestPoolResolver"/>
/// at claim time, not at submit. GateKey is null at submit and stamped by the ledger on claim.</summary>
[JobPool("test-ai-servers")]
public sealed class PoolJob : Entity, IKoanJob<PoolJob>
{
    private sealed class State { public int Executions; public readonly ConcurrentQueue<(string WorkId, string GateKey)> ClaimedGates = new(); }
    private static readonly FlowState<State> Flow = new();
    public static int Executions => Volatile.Read(ref Flow.Value.Executions);

    /// <summary>Per-execution observations of ctx.State, keyed by work item (AE-18).</summary>
    public static ConcurrentQueue<(string WorkId, string GateKey)> ClaimedGates => Flow.Value.ClaimedGates;

    public static Task Execute(PoolJob job, JobContext ctx, CancellationToken ct)
    {
        var state = Flow.Value;
        Interlocked.Increment(ref state.Executions);
        state.ClaimedGates.Enqueue((job.Id, ctx.State.GateKey ?? ""));
        return Task.CompletedTask;
    }

    public static void Reset() => Flow.Reset();
}

/// <summary>Mutable pool resolver for JOBS-0007 tests: the test updates Members at runtime to simulate
/// admin add/remove of AiServer rows without restarting the harness.</summary>
public sealed class TestPoolResolver : IJobPoolResolver
{
    private volatile IReadOnlyList<string> _members;

    public TestPoolResolver(IReadOnlyList<string> members) => _members = members;

    public string PoolName => "test-ai-servers";
    public int CapacityPerMember { get; set; } = 1;
    public IReadOnlyList<string> Members { get => _members; set => _members = value; }

    public Task<IReadOnlyList<string>> GetMembers(CancellationToken ct) => Task.FromResult(_members);
}

/// <summary>Cursor-conveyor (JOBS-0005 §19.4): processes one window of a (fake) source, advances its own cursor, and
/// re-queues ITSELF at the next window via <c>ctx.ContinueWith</c>. Bounded to ~1 active ledger row — it drains a large
/// source without minting a row per item. Uses only existing verbs (ContinueWith + conditional auto-save §17.1).</summary>
public sealed class Conveyor : Entity, IKoanJob<Conveyor>
{
    public const string Pull = nameof(Pull);
    public int Offset { get; set; }
    public int Window { get; set; } = 100;
    public int Total { get; set; } = 1000;
    private sealed class State { public int ItemsProcessed; public int WindowsRun; }
    private static readonly FlowState<State> Flow = new();
    public static int ItemsProcessed => Volatile.Read(ref Flow.Value.ItemsProcessed);
    public static int WindowsRun => Volatile.Read(ref Flow.Value.WindowsRun);

    public static Task Execute(Conveyor c, JobContext ctx, CancellationToken ct)
    {
        var state = Flow.Value;
        var count = Math.Min(c.Window, c.Total - c.Offset);
        Interlocked.Add(ref state.ItemsProcessed, count);
        Interlocked.Increment(ref state.WindowsRun);
        c.Offset += count;                          // advance the cursor on THIS entity (auto-saved §17.1)
        if (c.Offset < c.Total) ctx.ContinueWith(Pull);   // re-queue the same work-item at the next window
        return Task.CompletedTask;
    }

    public static void Reset() => Flow.Reset();
}
