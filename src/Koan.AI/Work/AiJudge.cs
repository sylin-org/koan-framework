using System.Reflection;

namespace Koan.AI;

public enum JudgeDisposition
{
    Passed,
    Rejected,
    Uncertain
}

public sealed record JudgeVerdict(
    JudgeDisposition Disposition,
    double Confidence,
    string? Why = null,
    string? Model = null)
{
    public bool Passed => Disposition == JudgeDisposition.Passed;
    public bool Rejected => Disposition == JudgeDisposition.Rejected;
    public bool Uncertain => Disposition == JudgeDisposition.Uncertain;
}

public abstract class AiJudge : IAiWork<(string Candidate, string? Reference), JudgeVerdict>
{
    public virtual Task<JudgeVerdict> EvaluateAsync(
        string candidate,
        string? reference = null,
        CancellationToken ct = default)
    {
        if (this is AiJudge<string> stringJudge && reference is null)
        {
            return stringJudge.EvaluateAsync(candidate, ct);
        }

        var type = GetType();
        var (prompt, passAbove, rejectBelow, escalateUncertain, source, model) = ResolveWorkMetadata(type);
        return Ai.Judge(
            candidate,
            reference,
            instruction: prompt,
            passAbove: passAbove,
            rejectBelow: rejectBelow,
            source: source,
            model: model,
            escalateUncertain: escalateUncertain,
            ct: ct);
    }

    internal static (
        string? Prompt,
        double PassAbove,
        double RejectBelow,
        bool EscalateUncertain,
        string? Source,
        string? Model) ResolveWorkMetadata(Type workType)
    {
        if (AiWorkRegistry.TryGet(workType, out var descriptor) && descriptor is not null)
        {
            return (
                descriptor.PromptTemplate,
                descriptor.PassAbove ?? 0.80,
                descriptor.RejectBelow ?? 0.35,
                descriptor.EscalateUncertain ?? true,
                descriptor.Source,
                descriptor.Model);
        }

        var prompt = workType.GetCustomAttribute<PromptAttribute>(inherit: true)?.Template;
        var attr = workType.GetCustomAttribute<AiEvaluatorAttribute>(inherit: true);
        return (
            prompt,
            attr?.PassAbove ?? 0.80,
            attr?.RejectBelow ?? 0.35,
            attr?.EscalateUncertain ?? true,
            attr?.Source,
            attr?.Model);
    }
}

public abstract class AiJudge<TIn> : AiJudge, IAiWork<TIn, JudgeVerdict>
{
    public virtual Task<JudgeVerdict> EvaluateAsync(TIn input, CancellationToken ct = default)
    {
        var type = GetType();
        var (promptTemplate, passAbove, rejectBelow, escalateUncertain, source, model) = ResolveWorkMetadata(type);
        var rendered = AiTemplateRenderer.Render(promptTemplate, input);
        var candidateText = AiTemplateRenderer.FormatInput(input);
        return Ai.Judge(
            candidateText,
            reference: null,
            instruction: rendered ?? promptTemplate,
            passAbove: passAbove,
            rejectBelow: rejectBelow,
            source: source,
            model: model,
            escalateUncertain: escalateUncertain,
            ct: ct);
    }
}

public static class AiJudgeExtensions
{
    extension<TJudge>(TJudge) where TJudge : AiJudge, new()
    {
        public static Task<JudgeVerdict> Judge(
            string candidate,
            string? reference = null,
            CancellationToken ct = default)
            => new TJudge().EvaluateAsync(candidate, reference, ct);

        public static Task<JudgeVerdict> Judge<TIn>(
            TIn input,
            CancellationToken ct = default)
        {
            var instance = new TJudge();
            if (instance is AiJudge<TIn> typed)
            {
                return typed.EvaluateAsync(input, ct);
            }

            return instance.EvaluateAsync(AiTemplateRenderer.FormatInput(input), null, ct);
        }
    }

    public static Task<JudgeVerdict> Verify(
        this string candidate,
        object against,
        double passAbove = 0.80,
        double rejectBelow = 0.35,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(against);
        var reference = against is string s ? s : AiTemplateRenderer.FormatInput(against);
        return Ai.Judge(
            candidate,
            reference,
            instruction: null,
            passAbove: passAbove,
            rejectBelow: rejectBelow,
            ct: ct);
    }
}
