using DuckDB.NET.Data;
using DuckDB.NET.Native;
using Koan.Data.Abstractions.Failures;

namespace Koan.Data.Connector.DuckDb.Runtime;

/// <summary>
/// What DuckDB's own error types mean, in Data's vocabulary. Constraint violations are classified by
/// <see cref="DuckDBErrorType"/> and never by message text, so Data can report a unique-value conflict without
/// naming the constraint (DATA-0150).
/// </summary>
internal sealed class DuckDbFailureClassifier : IDataFailureClassifier
{
    public bool TryClassify(Exception nativeFailure, DataFailureContext context, out DataFailure failure)
    {
        if (nativeFailure is DuckDBException { ErrorType: DuckDBErrorType.Constraint })
        {
            failure = new DataFailure(
                UniqueValueConflictException.FailureCode,
                DataFailureKind.UniqueConflict,
                DataCommitOutcome.NotCommitted,
                DataRetryDisposition.Never,
                DataReplayDisposition.Never);
            return true;
        }

        failure = default!;
        return false;
    }
}
