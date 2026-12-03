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
