using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Models;
using Koan.Core.Hosting.App;
using Koan.Core.Json;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Jobs;

namespace Koan.AI;

/// <summary>
/// Execution status for a background <see cref="PlaybookJob"/>.
/// </summary>
public enum PlaybookJobStatus
{
    Pending = 0,
    Running = 1,
    Completed = 2,
    Failed = 3
}

/// <summary>
/// Durable <see cref="Koan.Jobs"/> work-item that runs an <see cref="AiPlaybook{TIn, TOut}"/>
/// against a persisted entity in the enqueuing tenant/scope context, tracing steps and forwarding
/// step progress to the job ledger.
/// </summary>
[Storage(Name = "PlaybookJobs")]
[FrameworkEntity]
public sealed class PlaybookJob : Entity, IKoanJob<PlaybookJob>
{
    private static readonly ConcurrentDictionary<(Type Playbook, Type Input, Type Output, Type LoadEntity), Func<PlaybookJob, JobContext, CancellationToken, Task>> DispatchCache = new();

    private static readonly MethodInfo ExecuteTypedMethod = typeof(PlaybookJob)
        .GetMethod(nameof(ExecuteTyped), BindingFlags.Static | BindingFlags.NonPublic)!;

    public string PlaybookType { get; set; } = "";

    public string InputType { get; set; } = "";

    public string OutputType { get; set; } = "";

    public string EntityType { get; set; } = "";

    public string EntityId { get; set; } = "";

    public PlaybookJobStatus Status { get; set; } = PlaybookJobStatus.Pending;

    public string? Summary { get; set; }

    public string? OutputJson { get; set; }

    public int StepCount { get; set; }

    public int TokensUsed { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? CompletedAt { get; set; }

    public static Task Execute(PlaybookJob job, JobContext ctx, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(ctx);

        var playbookType = Type.GetType(job.PlaybookType, throwOnError: true)!;
        var inputType = Type.GetType(job.InputType, throwOnError: true)!;
        var outputType = Type.GetType(job.OutputType, throwOnError: true)!;
        var entityType = string.IsNullOrWhiteSpace(job.EntityType)
            ? inputType
            : Type.GetType(job.EntityType, throwOnError: true)!;

        var dispatcher = DispatchCache.GetOrAdd(
            (playbookType, inputType, outputType, entityType),
            static key =>
            {
                if (!RuntimeFeature.IsDynamicCodeSupported && (key.Playbook.IsValueType || key.Input.IsValueType || key.Output.IsValueType || key.LoadEntity.IsValueType))
                {
                    throw new NotSupportedException(
                        $"PlaybookJob cannot dynamically close ExecuteTyped over value type(s) ({key.Playbook.Name}, {key.Input.Name}, {key.Output.Name}, {key.LoadEntity.Name}) " +
                        "when dynamic code is unavailable (NativeAOT). Enqueue via a typed AiPlaybook<TEntity, TOut>.Enqueue(entity) call " +
                        "or use reference-type playbook inputs and outputs for cold-rehydrated jobs.");
                }

                var closed = ExecuteTypedMethod.MakeGenericMethod(key.Playbook, key.Input, key.Output, key.LoadEntity);
                return closed.CreateDelegate<Func<PlaybookJob, JobContext, CancellationToken, Task>>();
            });

        return dispatcher(job, ctx, ct);
    }

    internal static void RegisterTypedDispatcher<TEntity, TOut>(Type playbookType)
        where TEntity : class, IEntity<string>
    {
        DispatchCache.TryAdd(
            (playbookType, typeof(TEntity), typeof(TOut), typeof(TEntity)),
            (job, ctx, ct) => ExecuteWithTypedOutput<TEntity, TOut>(playbookType, job, ctx, ct));
    }

    internal static void RegisterTypedDispatcher<TPlaybook, TEntity, TOut>()
        where TPlaybook : AiPlaybook<TEntity, TOut>, new()
        where TEntity : class, IEntity<string>
    {
        DispatchCache.TryAdd(
            (typeof(TPlaybook), typeof(TEntity), typeof(TOut), typeof(TEntity)),
            static (job, ctx, ct) => ExecuteTyped<TPlaybook, TEntity, TOut, TEntity>(job, ctx, ct));
    }

    private static Task ExecuteTyped<TPlaybook, TIn, TOut, TLoadEntity>(
        PlaybookJob job,
        JobContext ctx,
        CancellationToken ct)
        where TPlaybook : AiPlaybook<TIn, TOut>, new()
        where TLoadEntity : class, IEntity<string>, TIn
        => ExecuteCoreAsync<TIn, TOut, TLoadEntity>(
            job,
            ctx,
            typeof(TPlaybook),
            static () => new TPlaybook(),
            ct);

    private static Task ExecuteWithTypedOutput<TEntity, TOut>(
        Type playbookType,
        PlaybookJob job,
        JobContext ctx,
        CancellationToken ct)
        where TEntity : class, IEntity<string>
        => ExecuteCoreAsync<TEntity, TOut, TEntity>(
            job,
            ctx,
            playbookType,
            () => (AiPlaybook<TEntity, TOut>)Activator.CreateInstance(playbookType)!,
            ct);

    private static async Task ExecuteCoreAsync<TIn, TOut, TLoadEntity>(
        PlaybookJob job,
        JobContext ctx,
        Type playbookType,
        Func<AiPlaybook<TIn, TOut>> createPlaybook,
        CancellationToken ct)
        where TLoadEntity : class, IEntity<string>, TIn
    {
        job.Status = PlaybookJobStatus.Running;
        await ctx.Progress(0.05, $"Loading {typeof(TLoadEntity).Name}/{job.EntityId}...").ConfigureAwait(false);

        var entity = await Data<TLoadEntity, string>.Get(job.EntityId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                $"Entity '{typeof(TLoadEntity).Name}' with id '{job.EntityId}' was not found.");

        await ctx.Progress(0.15, $"Running {playbookType.Name}...").ConfigureAwait(false);

        var runner = ResolvePlaybookRunner(playbookType, createPlaybook, entity, ct);

        AiTraced<TOut> traced;
        using (CreateProgressScope(ctx))
        {
            traced = await Ai.Traced(runner).ConfigureAwait(false);
        }

        var receipt = traced.Receipt;
        var summary = BuildSummary<TLoadEntity>(playbookType, job.EntityId, receipt);

        job.Status = PlaybookJobStatus.Completed;
        job.Summary = summary;
        job.OutputJson = traced.Value switch
        {
            null => null,
            string s => s,
            _ => JsonSerializer.Serialize(traced.Value, KoanJson.WireOptions)
        };
        job.StepCount = receipt.Steps.Count;
        job.TokensUsed = receipt.TokensIn + receipt.TokensOut;
        job.CompletedAt = DateTimeOffset.UtcNow;

        await ctx.Progress(1.0, summary).ConfigureAwait(false);
    }

    private static Func<Task<TOut>> ResolvePlaybookRunner<TIn, TOut>(
        Type playbookType,
        Func<AiPlaybook<TIn, TOut>> createPlaybook,
        TIn input,
        CancellationToken ct)
    {
        var executeMethod = playbookType.GetMethod(
            nameof(AiPlaybook<TIn, TOut>.ExecuteAsync),
            BindingFlags.Public | BindingFlags.Instance,
            binder: null,
            [typeof(TIn), typeof(CancellationToken)],
            modifiers: null);

        if (executeMethod is not null && executeMethod.DeclaringType != typeof(AiPlaybook<TIn, TOut>))
        {
            return () => createPlaybook().ExecuteAsync(input, ct);
        }

        var staticRunWithCt = playbookType.GetMethod(
            "Run",
            BindingFlags.Public | BindingFlags.Static,
            binder: null,
            [typeof(TIn), typeof(CancellationToken)],
            modifiers: null);
        if (staticRunWithCt is not null && typeof(Task<TOut>).IsAssignableFrom(staticRunWithCt.ReturnType))
        {
            return () => InvokeStaticRun<TOut>(staticRunWithCt, [input, ct]);
        }

        var staticRun = playbookType.GetMethod(
            "Run",
            BindingFlags.Public | BindingFlags.Static,
            binder: null,
            [typeof(TIn)],
            modifiers: null);
        if (staticRun is not null && typeof(Task<TOut>).IsAssignableFrom(staticRun.ReturnType))
        {
            return () => InvokeStaticRun<TOut>(staticRun, [input]);
        }

        return () => createPlaybook().ExecuteAsync(input, ct);
    }

    private static Task<TOut> InvokeStaticRun<TOut>(MethodInfo method, object?[] args)
    {
        try
        {
            return (Task<TOut>)method.Invoke(null, args)!;
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    private static IDisposable? CreateProgressScope(JobContext ctx)
    {
        var inner = Ai.TryResolve();
        return inner is null ? null : Ai.With(new ProgressReportingPipeline(inner, ctx));
    }

    private static string BuildSummary<TEntity>(Type playbookType, string entityId, AiReceipt receipt)
    {
        var totalTokens = receipt.TokensIn + receipt.TokensOut;
        return $"{playbookType.Name} completed for {typeof(TEntity).Name}/{entityId} " +
               $"({receipt.Steps.Count} step(s), {totalTokens} tokens, {receipt.Latency.TotalMilliseconds:F0} ms)";
    }

    private sealed class ProgressReportingPipeline(IAiPipeline inner, JobContext ctx) : IAiPipeline
    {
        private int _stepCount;

        public async Task<AiChatResponse> Prompt(AiChatRequest request, CancellationToken ct = default)
        {
            var response = await inner.Prompt(request, ct).ConfigureAwait(false);
            await ReportStep("Prompt", response.Model ?? request.Model).ConfigureAwait(false);
            return response;
        }

        public async IAsyncEnumerable<AiChatChunk> Stream(
            AiChatRequest request,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            var model = request.Model;
            await foreach (var chunk in inner.Stream(request, ct).ConfigureAwait(false))
            {
                model ??= chunk.Model;
                yield return chunk;
            }

            await ReportStep("Stream", model).ConfigureAwait(false);
        }

        public async Task<AiEmbeddingsResponse> Embed(AiEmbeddingsRequest request, CancellationToken ct = default)
        {
            var response = await inner.Embed(request, ct).ConfigureAwait(false);
            await ReportStep("Embed", response.Model ?? request.Model).ConfigureAwait(false);
            return response;
        }

        public async Task<string> Prompt(string message, string? model = null, AiPromptOptions? opts = null, CancellationToken ct = default)
        {
            var result = await inner.Prompt(message, model, opts, ct).ConfigureAwait(false);
            await ReportStep("Prompt", model).ConfigureAwait(false);
            return result;
        }

        public async IAsyncEnumerable<AiChatChunk> Stream(
            string message,
            string? model = null,
            AiPromptOptions? opts = null,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            var resolvedModel = model;
            await foreach (var chunk in inner.Stream(message, model, opts, ct).ConfigureAwait(false))
            {
                resolvedModel ??= chunk.Model;
                yield return chunk;
            }

            await ReportStep("Stream", resolvedModel).ConfigureAwait(false);
        }

        private Task ReportStep(string kind, string? model)
        {
            if (ctx.HasStructuredSteps)
                return Task.CompletedTask;

            var step = Interlocked.Increment(ref _stepCount);
            var fraction = 0.15 + 0.80 * (step / (double)(step + 2));
            var label = string.IsNullOrWhiteSpace(model) ? kind : $"{kind} ({model})";
            return ctx.Progress(Math.Min(0.95, fraction), $"Completed step {step}: {label}");
        }
    }
}

public static class PlaybookJobExtensions
{
    private const string SubmitOperation = "playbook job submission";

    /// <summary>
    /// Enqueues a durable <see cref="Koan.Jobs"/> job to run <paramref name="playbook"/> against <paramref name="entity"/>.
    /// </summary>
    public static Task<JobHandle> Enqueue<TEntity, TOut>(
        this AiPlaybook<TEntity, TOut> playbook,
        TEntity entity,
        CancellationToken ct = default)
        where TEntity : class, IEntity<string>
    {
        ArgumentNullException.ThrowIfNull(playbook);
        var playbookType = playbook.GetType();
        PlaybookJob.RegisterTypedDispatcher<TEntity, TOut>(playbookType);
        return EnqueueCore(playbookType, typeof(TEntity), typeof(TEntity), typeof(TOut), entity, ct);
    }

    /// <summary>
    /// Enqueues a durable <see cref="Koan.Jobs"/> job to run <typeparamref name="TPlaybook"/> against <paramref name="entity"/>.
    /// </summary>
    public static Task<JobHandle> Enqueue<TPlaybook, TEntity, TOut>(
        this TPlaybook playbook,
        TEntity entity,
        CancellationToken ct = default)
        where TPlaybook : AiPlaybook<TEntity, TOut>, new()
        where TEntity : class, IEntity<string>
    {
        ArgumentNullException.ThrowIfNull(playbook);
        PlaybookJob.RegisterTypedDispatcher<TPlaybook, TEntity, TOut>();
        return EnqueueCore(typeof(TPlaybook), typeof(TEntity), typeof(TEntity), typeof(TOut), entity, ct);
    }

    extension<TPlaybook>(TPlaybook) where TPlaybook : IAiWork, new()
    {
        /// <summary>
        /// Enqueues a durable <see cref="Koan.Jobs"/> job to run <typeparamref name="TPlaybook"/> against <paramref name="entity"/>.
        /// </summary>
        public static Task<JobHandle> Enqueue<TEntity>(
            TEntity entity,
            CancellationToken ct = default)
            where TEntity : class, IEntity<string>
        {
            ArgumentNullException.ThrowIfNull(entity);
            var (inputType, outputType) = ResolvePlaybookSignature(typeof(TPlaybook), typeof(TEntity));
            return EnqueueCore(typeof(TPlaybook), inputType, typeof(TEntity), outputType, entity, ct);
        }
    }

    private static Task<JobHandle> EnqueueCore(
        Type playbookType,
        Type inputType,
        Type entityType,
        Type outputType,
        IEntity<string> entity,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entity);
        if (string.IsNullOrWhiteSpace(entity.Id))
        {
            throw new ArgumentException("Entity Id must be non-empty when enqueuing a playbook job.", nameof(entity));
        }

        if (playbookType.IsAbstract || playbookType.GetConstructor(Type.EmptyTypes) is null)
        {
            throw new InvalidOperationException(
                $"Playbook type '{playbookType.Name}' must be a concrete class with a public parameterless constructor.");
        }

        var coordinator = AppHost.GetRequiredService<IJobCoordinator>(SubmitOperation);
        var job = new PlaybookJob
        {
            PlaybookType = playbookType.AssemblyQualifiedName!,
            InputType = inputType.AssemblyQualifiedName!,
            OutputType = outputType.AssemblyQualifiedName!,
            EntityType = entityType.AssemblyQualifiedName!,
            EntityId = entity.Id,
            Status = PlaybookJobStatus.Pending,
            CreatedAt = DateTimeOffset.UtcNow
        };

        return coordinator.SubmitAsync(job, "", null, ct);
    }

    private static (Type InputType, Type OutputType) ResolvePlaybookSignature(Type playbookType, Type entityType)
    {
        for (var current = playbookType; current is not null && current != typeof(object); current = current.BaseType)
        {
            if (current.IsGenericType && current.GetGenericTypeDefinition() == typeof(AiPlaybook<,>))
            {
                var args = current.GetGenericArguments();
                if (!args[0].IsAssignableFrom(entityType))
                {
                    throw new ArgumentException(
                        $"Playbook '{playbookType.Name}' expects input '{args[0].Name}', which is incompatible with entity '{entityType.Name}'.",
                        nameof(entityType));
                }

                return (args[0], args[1]);
            }
        }

        throw new InvalidOperationException(
            $"Type '{playbookType.Name}' does not inherit from AiPlaybook<TIn, TOut> and cannot be enqueued as a playbook.");
    }
}
