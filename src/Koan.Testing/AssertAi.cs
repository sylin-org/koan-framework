using Koan.AI;
using Xunit;

namespace Koan.Testing;

public static class AssertAi
{
    public static void Passed(JudgeVerdict verdict, double? minConfidence = null)
    {
        ArgumentNullException.ThrowIfNull(verdict);

        if (!verdict.Passed)
        {
            Assert.Fail(
                $"Expected judge verdict to be Passed, but was {verdict.Disposition} " +
                $"(confidence={verdict.Confidence:F3}, why={verdict.Why ?? "(none)"}).");
        }

        if (minConfidence is { } min && verdict.Confidence < min)
        {
            Assert.Fail(
                $"Expected judge verdict confidence >= {min:F3}, but was {verdict.Confidence:F3} " +
                $"(why={verdict.Why ?? "(none)"}).");
        }
    }

    public static void Rejected(JudgeVerdict verdict)
    {
        ArgumentNullException.ThrowIfNull(verdict);

        if (!verdict.Rejected)
        {
            Assert.Fail(
                $"Expected judge verdict to be Rejected, but was {verdict.Disposition} " +
                $"(confidence={verdict.Confidence:F3}, why={verdict.Why ?? "(none)"}).");
        }
    }

    public static async Task GroundedAsync(
        string candidate,
        object against,
        double passAbove = 0.80,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(candidate);
        ArgumentNullException.ThrowIfNull(against);

        var verdict = await candidate.Verify(against, passAbove: passAbove, ct: ct).ConfigureAwait(false);
        if (!verdict.Passed)
        {
            Assert.Fail(
                $"Expected candidate to be grounded against reference (passAbove={passAbove:F3}), " +
                $"but verdict was {verdict.Disposition} (confidence={verdict.Confidence:F3}, why={verdict.Why ?? "(none)"}).");
        }
    }

    public static void WithinBudget<T>(
        AiTraced<T> traced,
        int? maxSteps = null,
        int? maxTokens = null,
        TimeSpan? maxLatency = null)
    {
        ArgumentNullException.ThrowIfNull(traced);

        var receipt = traced.Receipt;
        var violations = new List<string>();

        if (maxSteps is { } stepLimit && receipt.Steps.Count > stepLimit)
        {
            violations.Add($"steps={receipt.Steps.Count} exceeded maxSteps={stepLimit}");
        }

        var totalTokens = receipt.TokensIn + receipt.TokensOut;
        if (maxTokens is { } tokenLimit && totalTokens > tokenLimit)
        {
            violations.Add($"tokens={totalTokens} (in={receipt.TokensIn}, out={receipt.TokensOut}) exceeded maxTokens={tokenLimit}");
        }

        if (maxLatency is { } latencyLimit && receipt.Latency > latencyLimit)
        {
            violations.Add($"latency={receipt.Latency.TotalMilliseconds:F1}ms exceeded maxLatency={latencyLimit.TotalMilliseconds:F1}ms");
        }

        if (violations.Count > 0)
        {
            Assert.Fail("AI execution exceeded budget:\n  " + string.Join("\n  ", violations));
        }
    }
}
