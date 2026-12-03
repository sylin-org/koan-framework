using Koan.Core.Failures;
using Koan.Data.Abstractions.Failures;
using Microsoft.Data.SqlClient;

namespace Koan.Data.Connector.SqlServer.Runtime;

/// <summary>
/// What SQL Server's own error numbers mean, in Data's vocabulary.
///
/// <para>Only deadlock victims (<c>1205</c>) and unique-key violations (<c>2601</c>, <c>2627</c>) are classified,
/// strictly by error number and never by localized message text. Every field of a <see cref="DataFailure"/> is a
/// claim a caller may act on — a wrong commit-outcome turns a retry into a double execution — so this states what
/// the store guarantees and nothing more.</para>
/// </summary>
internal sealed class SqlServerFailureClassifier : IDataFailureClassifier
{
    /// <summary>"Transaction was deadlocked on lock resources and has been chosen as the deadlock victim."</summary>
    internal const int DeadlockVictim = 1205;

    /// <summary>"Cannot insert duplicate key row in object with unique index."</summary>
    internal const int UniqueIndexViolation = 2601;

    /// <summary>"Violation of PRIMARY KEY / UNIQUE KEY constraint."</summary>
    internal const int UniqueConstraintViolation = 2627;

    public bool TryClassify(Exception nativeFailure, DataFailureContext context, out DataFailure failure)
    {
        // By number, never by message: the contract forbids classifying on message text, and the text is
        // localized. A SqlException carries a collection — a deadlock can arrive behind another error — so the
        // whole collection is searched rather than just Number, which reports only the first.
        if (nativeFailure is SqlException sql)
        {
            foreach (SqlError error in sql.Errors)
            {
                if (TryClassifyNumber(error.Number, out failure))
                    return true;
            }
        }

        failure = default!;
        return false;
    }

    internal static bool TryClassifyNumber(int errorNumber, out DataFailure failure)
    {
        switch (errorNumber)
        {
            case DeadlockVictim:
                failure = Deadlocked();
                return true;
            case UniqueIndexViolation:
            case UniqueConstraintViolation:
                failure = UniqueConflict();
                return true;
            default:
                failure = default!;
                return false;
        }
    }

    /// <summary>
    /// The deadlock classification on its own, so a spec can assert it without a <see cref="SqlException"/> —
    /// that type cannot be constructed outside the driver.
    ///
    /// <para><see cref="DataCommitOutcome.NotCommitted"/> is the strong half: SQL Server has already rolled the
    /// victim back, so a repeat cannot double anything. <see cref="DataRetryDisposition.RequiresIdempotency"/>
    /// is deliberately weaker than the rollback alone would allow — the enum has no "always safe" and
    /// overstating safety here is the expensive direction to be wrong in.</para>
    /// </summary>
    internal static DataFailure Deadlocked() => new(
        $"sqlserver:{DeadlockVictim}",
        AdapterFailureKind.Conflict,
        DataCommitOutcome.NotCommitted,
        DataRetryDisposition.RequiresIdempotency,
        DataReplayDisposition.RequiresIdempotency);

    /// <summary>
    /// The unique-value conflict classification (<c>2601</c> / <c>2627</c>), reported without naming the index
    /// (DATA-0150). The failing statement was rolled back and must not be retried or replayed.
    /// </summary>
    internal static DataFailure UniqueConflict() => new(
        UniqueValueConflictException.FailureCode,
        DataFailureKind.UniqueConflict,
        DataCommitOutcome.NotCommitted,
        DataRetryDisposition.Never,
        DataReplayDisposition.Never);
}
