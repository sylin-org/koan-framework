using Koan.Core.Failures;

namespace Koan.Data.Abstractions.Failures;

/// <summary>Stable, redacted failure facts returned by an adapter translator to Data.</summary>
public sealed class DataFailure
{
    /// <summary>A failure whose meaning is a core kind, or a core kind with a <see cref="DataFailureKind"/> over
    /// it, as an adapter's <see cref="FailureMap"/> yields it.</summary>
    /// <exception cref="ArgumentException">The family kind is not a <see cref="DataFailureKind"/>, or does not sit
    /// over the core kind it refines.</exception>
    public DataFailure(
        string code,
        FailureMeaning meaning,
        DataCommitOutcome commitOutcome,
        DataRetryDisposition retry,
        DataReplayDisposition replay,
        string? evidenceReference = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        DataKind = meaning.FamilyKind switch
        {
            null => null,
            DataFailureKind dataKind when meaning.Kind == CoreKindOf(dataKind) => dataKind,
            DataFailureKind dataKind => throw new ArgumentException(
                $"{dataKind} refines {CoreKindOf(dataKind)}, not {meaning.Kind}.", nameof(meaning)),
            var other => throw new ArgumentException(
                $"A Data failure carries a DataFailureKind, not a {other.GetType().Name}.", nameof(meaning))
        };
        if (commitOutcome is DataCommitOutcome.Committed or DataCommitOutcome.Unknown &&
            replay != DataReplayDisposition.Never)
        {
            throw new ArgumentException(
                "A committed or outcome-unknown operation can never be replayed automatically.",
                nameof(replay));
        }

        Code = code.Trim();
        Kind = meaning.Kind;
        CommitOutcome = commitOutcome;
        Retry = retry;
        Replay = replay;
        EvidenceReference = string.IsNullOrWhiteSpace(evidenceReference) ? null : evidenceReference.Trim();
    }

    /// <summary>A failure of a kind Data adds, over the core kind it refines.</summary>
    public DataFailure(
        string code,
        DataFailureKind kind,
        DataCommitOutcome commitOutcome,
        DataRetryDisposition retry,
        DataReplayDisposition replay,
        string? evidenceReference = null)
        : this(code, new FailureMeaning(CoreKindOf(kind), kind), commitOutcome, retry, replay, evidenceReference)
    {
    }

    /// <summary>The core kind each <see cref="DataFailureKind"/> refines.</summary>
    public static AdapterFailureKind CoreKindOf(DataFailureKind kind) => kind switch
    {
        DataFailureKind.UniqueConflict => AdapterFailureKind.Conflict,
        DataFailureKind.CrossScope => AdapterFailureKind.Forbidden,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
    };

    /// <summary>The public Problem / refusal word derived solely from the failure kind (R9).</summary>
    public static string ProblemWord(AdapterFailureKind kind, DataFailureKind? dataKind = null) => dataKind switch
    {
        DataFailureKind.UniqueConflict => UniqueValueConflictException.FailureCode,
        DataFailureKind.CrossScope => "cross-scope",
        _ => kind switch
        {
            AdapterFailureKind.Unreachable => "unreachable",
            AdapterFailureKind.Timeout => "timeout",
            AdapterFailureKind.Unauthenticated => "unauthenticated",
            AdapterFailureKind.Forbidden => "forbidden",
            AdapterFailureKind.RateLimited => "rate-limited",
            AdapterFailureKind.Overloaded => "overloaded",
            AdapterFailureKind.InvalidRequest => "invalid-request",
            AdapterFailureKind.InvalidResponse => "invalid-response",
            AdapterFailureKind.NotFound => "not-found",
            AdapterFailureKind.Conflict => "conflict",
            AdapterFailureKind.Transient => "transient",
            _ => "unknown"
        }
    };

    /// <summary>
    /// Derives code, commit outcome, retry disposition, and replay disposition in one place from a classified
    /// <see cref="FailureMeaning"/> and boundary <see cref="DataFailureContext"/> (R8, R9).
    /// </summary>
    public static DataFailure FromMeaning(
        FailureMeaning meaning,
        DataFailureContext context,
        string? evidenceReference = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        var dataKind = meaning.FamilyKind as DataFailureKind?;
        var code = ProblemWord(meaning.Kind, dataKind);

        var commitOutcome = DeriveCommitOutcome(meaning.Kind, context);
        var retry = DeriveRetryDisposition(meaning.Kind, commitOutcome);
        var replay = DeriveReplayDisposition(meaning.Kind, commitOutcome);

        return new DataFailure(code, meaning, commitOutcome, retry, replay, evidenceReference);
    }

    private static DataCommitOutcome DeriveCommitOutcome(AdapterFailureKind kind, DataFailureContext context)
    {
        if (!context.Dispatched) return DataCommitOutcome.NotDispatched;

        return kind switch
        {
            AdapterFailureKind.Unreachable when !context.CommitBoundaryCrossed => DataCommitOutcome.NotCommitted,
            AdapterFailureKind.Unauthenticated or AdapterFailureKind.Forbidden or AdapterFailureKind.RateLimited
                or AdapterFailureKind.Overloaded or AdapterFailureKind.InvalidRequest or AdapterFailureKind.NotFound
                or AdapterFailureKind.Conflict or AdapterFailureKind.Transient => DataCommitOutcome.NotCommitted,
            _ => context.CommitBoundaryCrossed ? DataCommitOutcome.Unknown : DataCommitOutcome.NotCommitted
        };
    }

    private static DataRetryDisposition DeriveRetryDisposition(AdapterFailureKind kind, DataCommitOutcome outcome)
    {
        if (outcome == DataCommitOutcome.NotDispatched) return DataRetryDisposition.BeforeDispatchOnly;
        if (outcome != DataCommitOutcome.NotCommitted) return DataRetryDisposition.Never;

        return kind switch
        {
            AdapterFailureKind.Unreachable or AdapterFailureKind.RateLimited or AdapterFailureKind.Overloaded
                or AdapterFailureKind.Transient => DataRetryDisposition.RequiresIdempotency,
            _ => DataRetryDisposition.Never
        };
    }

    private static DataReplayDisposition DeriveReplayDisposition(AdapterFailureKind kind, DataCommitOutcome outcome)
    {
        if (outcome == DataCommitOutcome.NotDispatched) return DataReplayDisposition.BeforeDispatchOnly;
        if (outcome != DataCommitOutcome.NotCommitted) return DataReplayDisposition.Never;

        return kind switch
        {
            AdapterFailureKind.RateLimited or AdapterFailureKind.Overloaded or AdapterFailureKind.Transient
                => DataReplayDisposition.RequiresIdempotency,
            _ => DataReplayDisposition.Never
        };
    }

    public string Code { get; }

    /// <summary>The core kind; every reader understands it.</summary>
    public AdapterFailureKind Kind { get; }

    /// <summary>The kind Data adds over <see cref="Kind"/>, or null when the failure is only a core kind.</summary>
    public DataFailureKind? DataKind { get; }
    public DataCommitOutcome CommitOutcome { get; }
    public DataRetryDisposition Retry { get; }
    public DataReplayDisposition Replay { get; }
    public string Message => DataFailureCorrections.Message(Kind, DataKind);
    public string Correction => DataFailureCorrections.Correction(Kind, DataKind);
    public string? EvidenceReference { get; }
}
