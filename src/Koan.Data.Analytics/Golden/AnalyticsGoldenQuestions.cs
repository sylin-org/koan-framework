using Koan.Data.Abstractions.Analytics;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Analytics;

/// <summary>
/// A golden question: a declared question paired with the assertion that its answer must satisfy. Kept
/// deployments of this feature class ran known-answer checks continuously; killed ones skipped them —
/// so the harness is part of the module, not an afterthought.
/// </summary>
public sealed class AnalyticsGoldenQuestion
{
    public required string QuestionName { get; init; }

    /// <summary>Returns null when the answer is right, otherwise the reason it is wrong.</summary>
    public required Func<AnalyticsResult, string?> Assert { get; init; }
}

/// <summary>
/// The golden set of the host being composed. A golden question is declared like the question it checks: while the
/// host composes, inside <c>AddKoan(() =&gt; ...)</c>, an <c>IConfiguredEntity.Configure</c> method, or a module
/// registration. It joins that host's <see cref="AnalyticsCatalogRegistry"/>, so two hosts never share a golden set.
/// </summary>
public static class AnalyticsGoldenQuestions
{
    public static void Register(AnalyticsGoldenQuestion goldenQuestion)
    {
        ArgumentNullException.ThrowIfNull(goldenQuestion);
        AnalyticsCatalog.Declare($"AnalyticsGoldenQuestions.Register(\"{goldenQuestion.QuestionName}\")")
            .RegisterGolden(goldenQuestion);
    }

    /// <summary>The calling flow's host golden set; empty with no host.</summary>
    public static IReadOnlyList<AnalyticsGoldenQuestion> All() => AnalyticsCatalog.Find()?.Golden() ?? [];
}

/// <summary>Runs every golden question and reports the reasons wrong answers gave — empty is the green state.</summary>
public static class AnalyticsHarness
{
    public static async Task<IReadOnlyList<string>> Audit(IServiceProvider services, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        var failures = new List<string>();
        var registry = services.GetRequiredService<AnalyticsCatalogRegistry>();
        foreach (var golden in registry.Golden())
        {
            if (!registry.TryGet(golden.QuestionName, out var question))
            {
                failures.Add($"[{golden.QuestionName}] no such question — the golden set is stale.");
                continue;
            }
            AnalyticsResult answer;
            try
            {
                answer = await question.Execute(services, question.RowCap, null, ct).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                failures.Add($"[{golden.QuestionName}] threw {error.GetType().Name}: {error.Message}");
                continue;
            }
            if (golden.Assert(answer) is { } reason)
                failures.Add($"[{golden.QuestionName}] {reason}");
        }
        return failures;
    }
}
