using System.Globalization;
using Koan.Core.Failures;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core.Failures;

namespace Koan.Data.Connector.SqlServer.Tests.Specs;

/// <summary>
/// What SQL Server's error numbers mean in Data's vocabulary, and what that meaning earns.
///
/// <para>Dockerless: the <see cref="FailureMap"/> on <see cref="SqlServerProvider.Profile"/> is asserted directly by
/// error code string, because a <c>SqlException</c> cannot be constructed outside the driver and provoking a real
/// deadlock on demand is not a test. Every decision about deadlock victims (1205) and unique-key violations
/// (2601/2627) now lives on the provider's <see cref="FailureMap"/> (R8).</para>
/// </summary>
public sealed class SqlServerFailureClassifierSpec
{
    private static readonly DataFailureContext Context = new(
        "sqlserver", "Default", "job.claim", DataOperationEffect.Write,
        Dispatched: true, CommitBoundaryCrossed: true);

    private static FailureMap Failures => new SqlServerProvider().Profile.Failures!;

    [Fact(DisplayName = "SQL Server: a deadlock victim (1205) is a transient failure that did not commit")]
    public void A_deadlock_victim_is_a_transient_failure_permitting_idempotent_retry()
    {
        var meaning = Failures.Classify(SqlServerProvider.DeadlockVictim);
        meaning.Kind.Should().Be(AdapterFailureKind.Transient);
        meaning.FamilyKind.Should().BeNull();

        var failure = DataFailure.FromMeaning(meaning, Context);
        failure.Code.Should().Be("transient");
        failure.Kind.Should().Be(AdapterFailureKind.Transient);
        failure.DataKind.Should().BeNull();
        failure.CommitOutcome.Should().Be(DataCommitOutcome.NotCommitted,
            "SQL Server rolls the victim back before surfacing error 1205");
        failure.Retry.Should().Be(DataRetryDisposition.RequiresIdempotency);

        DataFailurePolicy.MayRetryIdempotent(
            new ProbeFailure(failure),
            Context,
            [new ProbeClassifier()]).Should().BeTrue();
    }

    [Theory(DisplayName = "SQL Server: unique violations (2601 and 2627) classify as unique-value conflicts that must not retry")]
    [InlineData(SqlServerProvider.UniqueIndexViolation)]
    [InlineData(SqlServerProvider.UniqueConstraintViolation)]
    public void Unique_violations_are_classified_as_non_retriable_unique_value_conflicts(int errorNumber)
    {
        var meaning = Failures.Classify(errorNumber);
        meaning.Kind.Should().Be(AdapterFailureKind.Conflict);
        meaning.FamilyKind.Should().Be(DataFailureKind.UniqueConflict);

        var failure = DataFailure.FromMeaning(meaning, Context);
        failure.Code.Should().Be(UniqueValueConflictException.FailureCode);
        failure.Kind.Should().Be(AdapterFailureKind.Conflict);
        failure.DataKind.Should().Be(DataFailureKind.UniqueConflict);
        failure.CommitOutcome.Should().Be(DataCommitOutcome.NotCommitted);
        failure.Retry.Should().Be(DataRetryDisposition.Never);
        failure.Replay.Should().Be(DataReplayDisposition.Never);

        DataFailurePolicy.MayRetryIdempotent(
            new ProbeFailure(failure),
            Context,
            [new ProbeClassifier()]).Should().BeFalse();
    }

    [Fact(DisplayName = "SQL Server: a failure it does not recognise stays unknown/raw")]
    public void An_unrecognised_failure_is_not_classified()
    {
        Failures.Classify(547).Kind.Should().Be(AdapterFailureKind.Unknown);
        Failures.Classify(new InvalidOperationException("something else"), out _).Kind
            .Should().Be(AdapterFailureKind.Unknown, "unclassified failures stay raw");
    }

    private sealed class ProbeFailure(DataFailure classification) : Exception
    {
        public DataFailure Classification => classification;
    }

    /// <summary>Stands in for the driver exception the map matches on, carrying the same verdict.</summary>
    private sealed class ProbeClassifier : IDataFailureClassifier
    {
        public bool TryClassify(Exception nativeFailure, DataFailureContext context, out DataFailure failure)
        {
            if (nativeFailure is ProbeFailure probe) { failure = probe.Classification; return true; }
            failure = default!;
            return false;
        }
    }
}
