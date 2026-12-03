using FirebirdSql.Data.FirebirdClient;
using Koan.Data.Abstractions.Failures;

namespace Koan.Data.Connector.Firebird.Runtime;

/// <summary>
/// What Firebird's own error codes mean, in Data's vocabulary. Only <c>335544665 isc_no_dup</c> and
/// <c>335544349 isc_unique_key_violation</c> are classified, by code and never by message text, so Data can report a
/// unique-value violation as a conflict without naming the index (DATA-0150).
/// </summary>
internal sealed class FirebirdFailureClassifier : IDataFailureClassifier
{
    internal const int IscNoDup = 335544665;
    internal const int IscUniqueKeyViolation = 335544349;

    public bool TryClassify(Exception nativeFailure, DataFailureContext context, out DataFailure failure)
    {
        if (nativeFailure is FbException error && IsDuplicate(error))
        {
            failure = UniqueConflict();
            return true;
        }

        failure = default!;
        return false;
    }

    internal static bool IsDuplicate(FbException error) =>
        IsDuplicateCode(error.ErrorCode) ||
        error.Errors.Cast<FbError>().Any(static item => IsDuplicateCode(item.Number));

    internal static bool IsDuplicateCode(int code) => code is IscNoDup or IscUniqueKeyViolation;

    internal static DataFailure UniqueConflict() => new(
        UniqueValueConflictException.FailureCode,
        DataFailureKind.UniqueConflict,
        DataCommitOutcome.NotCommitted,
        DataRetryDisposition.Never,
        DataReplayDisposition.Never);
}
