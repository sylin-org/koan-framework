using Koan.Data.Abstractions.Failures;
using MySqlConnector;

namespace Koan.Data.Connector.MySql.Runtime;

/// <summary>
/// What MySQL's error numbers mean, in Data's vocabulary. Only <c>1062 ER_DUP_ENTRY</c> is classified, by number and
/// never by message text, so Data can report it as a conflict without naming the index (DATA-0150). A statement that
/// raises it fails without committing its change.
/// </summary>
internal sealed class MySqlFailureClassifier : IDataFailureClassifier
{
    internal const int DuplicateEntry = 1062;

    public bool TryClassify(Exception nativeFailure, DataFailureContext context, out DataFailure failure)
    {
        if (nativeFailure is MySqlException error && IsDuplicate(error.Number))
        {
            failure = UniqueConflict();
            return true;
        }

        failure = default!;
        return false;
    }

    internal static bool IsDuplicate(int number) => number == DuplicateEntry;

    internal static DataFailure UniqueConflict() => new(
        UniqueValueConflictException.FailureCode,
        DataFailureKind.UniqueConflict,
        DataCommitOutcome.NotCommitted,
        DataRetryDisposition.Never,
        DataReplayDisposition.Never);
}
