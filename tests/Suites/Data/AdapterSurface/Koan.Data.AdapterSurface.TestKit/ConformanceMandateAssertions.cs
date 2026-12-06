using System;
using System.Text;
using AwesomeAssertions;
using Koan.Core.Failures;
using Koan.Core.Naming;
using Koan.Testing.Integration;
using Xunit;

namespace Koan.Data.AdapterSurface.TestKit;

/// <summary>
/// Shared failure-classification assertions reused by both record-plane (<see cref="DataAdapterConformance{TFixture}"/>)
/// and vector-plane conformance suites so identical mandate rules live in one place.
/// </summary>
public static class AdapterFailureAssertions
{
    public static void AssertClassifiedUnreachable(
        Exception ex,
        IntegrationHost? host,
        Func<IServiceProvider, Exception, (bool Matched, AdapterFailureKind Kind)>? fallbackClassify = null)
    {
        ArgumentNullException.ThrowIfNull(ex);

        AdapterFailureException? classifiedException = null;
        for (var cursor = ex; cursor is not null; cursor = cursor.InnerException)
        {
            if (cursor is AdapterFailureException afe)
            {
                classifiedException = afe;
                break;
            }
        }

        if (classifiedException is not null)
        {
            classifiedException.Kind.Should().BeOneOf(
                [AdapterFailureKind.Unreachable, AdapterFailureKind.Timeout],
                $"an unreachable store failure should classify as Unreachable or Timeout, not {classifiedException.Kind}");
            return;
        }

        if (host is not null && fallbackClassify is not null)
        {
            var (matched, kind) = fallbackClassify(host.Services, ex);
            matched.Should().BeTrue(
                $"an unreachable store failure must classify cleanly via FailureMap or classifier, but got raw {ex.GetType().Name}: {ex.Message}");
            kind.Should().BeOneOf(
                [AdapterFailureKind.Unreachable, AdapterFailureKind.Timeout],
                $"an unreachable store failure should classify as Unreachable or Timeout, not {kind}");
            return;
        }

        Assert.Fail($"Host failed against unreachable target without AdapterFailureException: {ex.GetType().Name}: {ex.Message}");
    }
}

/// <summary>
/// Shared partition-name grammar assertions reused by both record-plane and vector-plane <c>NameLimits</c> mandates.
/// </summary>
public static class NameLimitsAssertions
{
    public static (string LongA, string LongB) LongPartitionPair()
    {
        var prefix = $"nl-{Guid.CreateVersion7():n}-" + new string('p', 64);
        return ($"{prefix}-alpha-branch-001", $"{prefix}-bravo-branch-002");
    }

    public static void AssertDistinctWithinGrammar(string variantA, string variantB, NameGrammar grammar)
    {
        ArgumentNullException.ThrowIfNull(grammar);
        variantA.Should().NotBe(variantB, "long partition names sharing a prefix must stay distinct under store grammar");
        if (grammar.MaxBytes is { } maxBytes)
        {
            Encoding.UTF8.GetByteCount(variantA).Should().BeLessThanOrEqualTo(maxBytes);
            Encoding.UTF8.GetByteCount(variantB).Should().BeLessThanOrEqualTo(maxBytes);
        }
    }
}
