using System.Diagnostics;
using System.Reflection;
using Koan.AI.Caching;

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
    public virtual async Task<JudgeVerdict> EvaluateAsync(
        string candidate,
        string? reference = null,
        CancellationToken ct = default)
    {
        if (this is AiJudge<string> stringJudge && reference is null)
        {
            return await stringJudge.EvaluateAsync(candidate, ct).ConfigureAwait(false);
        }

        var type = GetType();
        var (prompt, passAbove, rejectBelow, escalateUncertain, source, model) = ResolveWorkMetadata(type);

        if (AiCache.TryGetPolicy(type, out var policy))
        {
            var modelOrSource = $"{source ?? ""}|{model ?? ""}|{passAbove}|{rejectBelow}|{escalateUncertain}";
            var cacheKey = AiCache.BuildKey(type, modelOrSource, $"{candidate}\0{reference ?? ""}", prompt);
            var sw = Stopwatch.StartNew();
            var (hit, cached) = await AiCache.TryGetAsync<JudgeVerdict>(cacheKey, ct).ConfigureAwait(false);
            if (hit && cached is not null)
            {
                sw.Stop();
                AiTraceScope.RecordStepStarted(new AiStepReceipt(type.Name, "CacheHit", "cache", cached.Model ?? model, null, null, TimeSpan.Zero, "cache-hit"));
                AiTraceScope.Record(new AiStepReceipt(type.Name, "CacheHit", "cache", cached.Model ?? model, 0, 0, sw.Elapsed, "cache-hit"));
                return cached;
            }

            var fresh = await Ai.Judge(
                candidate,
                reference,
                instruction: prompt,
                passAbove: passAbove,
                rejectBelow: rejectBelow,
                source: source,
                model: model,
                escalateUncertain: escalateUncertain,
                ct: ct).ConfigureAwait(false);
            await AiCache.SetAsync(cacheKey, fresh, policy, ct).ConfigureAwait(false);
            return fresh;
        }

        return await Ai.Judge(
            candidate,
            reference,
            instruction: prompt,
            passAbove: passAbove,
            rejectBelow: rejectBelow,
            source: source,
            model: model,
            escalateUncertain: escalateUncertain,
            ct: ct).ConfigureAwait(false);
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
    public virtual async Task<JudgeVerdict> EvaluateAsync(TIn input, CancellationToken ct = default)
    {
        var type = GetType();
        var (promptTemplate, passAbove, rejectBelow, escalateUncertain, source, model) = ResolveWorkMetadata(type);
        var rendered = AiTemplateRenderer.Render(promptTemplate, input);
        var candidateText = AiTemplateRenderer.FormatInput(input);
        var instruction = rendered ?? promptTemplate;

        if (AiCache.TryGetPolicy(type, out var policy))
        {
            var modelOrSource = $"{source ?? ""}|{model ?? ""}|{passAbove}|{rejectBelow}|{escalateUncertain}";
            var cacheKey = AiCache.BuildKey(type, modelOrSource, candidateText, instruction);
            var sw = Stopwatch.StartNew();
            var (hit, cached) = await AiCache.TryGetAsync<JudgeVerdict>(cacheKey, ct).ConfigureAwait(false);
            if (hit && cached is not null)
            {
                sw.Stop();
                AiTraceScope.RecordStepStarted(new AiStepReceipt(type.Name, "CacheHit", "cache", cached.Model ?? model, null, null, TimeSpan.Zero, "cache-hit"));
                AiTraceScope.Record(new AiStepReceipt(type.Name, "CacheHit", "cache", cached.Model ?? model, 0, 0, sw.Elapsed, "cache-hit"));
                return cached;
            }

            var fresh = await Ai.Judge(
                candidateText,
                reference: null,
                instruction: instruction,
                passAbove: passAbove,
                rejectBelow: rejectBelow,
                source: source,
                model: model,
                escalateUncertain: escalateUncertain,
                ct: ct).ConfigureAwait(false);
            await AiCache.SetAsync(cacheKey, fresh, policy, ct).ConfigureAwait(false);
            return fresh;
        }

        return await Ai.Judge(
            candidateText,
            reference: null,
            instruction: instruction,
            passAbove: passAbove,
            rejectBelow: rejectBelow,
            source: source,
            model: model,
            escalateUncertain: escalateUncertain,
            ct: ct).ConfigureAwait(false);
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
