using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using Koan.AI;
using Koan.AI.Contracts.Options;
using Koan.Data.Abstractions;
using Koan.Data.AI.Attributes;
using Koan.Storage.Abstractions;

namespace Koan.Data.AI.Workers;

/// <summary>
/// Per-mode analysis dispatch engine.
/// Executes each requested <see cref="MediaAnalysis"/> mode and <c>[Understand&lt;T&gt;]</c> target
/// against <see cref="Ai"/>, writing results back to entity properties.
/// Returns per-mode completion status for partial-success tracking.
/// </summary>
internal static class MediaAnalysisExecutor
{
    private static readonly ConcurrentDictionary<Type, Func<object, UnderstandTarget, byte[]?, CancellationToken, Task>> UnderstandDispatchCache = new();

    private static readonly MethodInfo ExecuteUnderstandCoreMethod = typeof(MediaAnalysisExecutor)
        .GetMethod(nameof(ExecuteUnderstandCoreAsync), BindingFlags.Static | BindingFlags.NonPublic)!;

    /// <summary>
    /// Executes all analysis modes and <c>[Understand&lt;T&gt;]</c> targets specified in <paramref name="metadata"/>
    /// against the provided <paramref name="content"/> bytes (or entity JSON for non-media <c>[Understand&lt;T&gt;]</c>),
    /// writing results into <paramref name="entity"/> properties.
    /// </summary>
    public static async Task<Dictionary<MediaAnalysis, ModeStatus>> Execute<TEntity>(
        TEntity entity,
        MediaAnalysisMetadata metadata,
        byte[]? content,
        CancellationToken ct) where TEntity : class
    {
        var results = new Dictionary<MediaAnalysis, ModeStatus>();

        if (content is { Length: > 0 })
        {
            if (metadata.Analysis.HasFlag(MediaAnalysis.Describe))
            {
                try
                {
                    var description = await Ai.Chat(
                        "Describe this image in detail, including objects, scene, mood, and notable features.",
                        new ChatOptions { Image = content },
                        ct).ConfigureAwait(false);
                    SetProperty(entity, metadata.DescriptionProperty, description);
                    results[MediaAnalysis.Describe] = new ModeStatus(true, DateTimeOffset.UtcNow, null);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    results[MediaAnalysis.Describe] = new ModeStatus(false, null, ex.Message);
                }
            }

            if (metadata.Analysis.HasFlag(MediaAnalysis.Ocr))
            {
                try
                {
                    var text = await Ai.Ocr(content, ct).ConfigureAwait(false);
                    SetProperty(entity, metadata.OcrTextProperty, text);
                    results[MediaAnalysis.Ocr] = new ModeStatus(true, DateTimeOffset.UtcNow, null);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    results[MediaAnalysis.Ocr] = new ModeStatus(false, null, ex.Message);
                }
            }

            if (metadata.Analysis.HasFlag(MediaAnalysis.Transcribe))
            {
                try
                {
                    var transcript = await Ai.Transcribe(content, ct).ConfigureAwait(false);
                    SetProperty(entity, metadata.TranscriptProperty, transcript);
                    results[MediaAnalysis.Transcribe] = new ModeStatus(true, DateTimeOffset.UtcNow, null);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    results[MediaAnalysis.Transcribe] = new ModeStatus(false, null, ex.Message);
                }
            }

            if (metadata.Analysis.HasFlag(MediaAnalysis.Classify))
            {
                try
                {
                    var classification = await Ai.Chat(
                        "Classify this image into a single category. Return only the category name.",
                        new ChatOptions { Image = content },
                        ct).ConfigureAwait(false);
                    SetProperty(entity, metadata.ClassifyProperty, classification?.Trim());
                    results[MediaAnalysis.Classify] = new ModeStatus(true, DateTimeOffset.UtcNow, null);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    results[MediaAnalysis.Classify] = new ModeStatus(false, null, ex.Message);
                }
            }

            if (metadata.Analysis.HasFlag(MediaAnalysis.Extract))
            {
                try
                {
                    var prompt = metadata.PromptName ?? "Extract structured data from this image as JSON.";
                    var extracted = await Ai.Chat(
                        prompt,
                        new ChatOptions { Image = content },
                        ct).ConfigureAwait(false);
                    SetProperty(entity, metadata.ExtractedDataProperty, extracted);
                    results[MediaAnalysis.Extract] = new ModeStatus(true, DateTimeOffset.UtcNow, null);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    results[MediaAnalysis.Extract] = new ModeStatus(false, null, ex.Message);
                }
            }
        }

        if (metadata.UnderstandTargets.Count > 0)
        {
            var allSucceeded = true;
            string? firstError = null;

            foreach (var target in metadata.UnderstandTargets)
            {
                if (!RuntimeFeature.IsDynamicCodeSupported && target.TargetType.IsValueType)
                {
                    throw new NotSupportedException(
                        $"[Understand<{target.TargetType.Name}>] on '{typeof(TEntity).Name}' cannot close over value type '{target.TargetType.Name}' " +
                        "when dynamic code is unavailable (NativeAOT). Use a reference-type DTO or record for [Understand<T>] under NativeAOT, " +
                        "or invoke entity.Understand<T>() directly.");
                }

                try
                {
                    var dispatcher = UnderstandDispatchCache.GetOrAdd(
                        target.TargetType,
                        static targetType =>
                        {
                            var closed = ExecuteUnderstandCoreMethod.MakeGenericMethod(targetType);
                            return closed.CreateDelegate<Func<object, UnderstandTarget, byte[]?, CancellationToken, Task>>();
                        });

                    await dispatcher(entity, target, content, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    allSucceeded = false;
                    firstError ??= ex.Message;
                }
            }

            if (!results.TryGetValue(MediaAnalysis.Extract, out var existing) || existing.Completed)
            {
                results[MediaAnalysis.Extract] = allSucceeded
                    ? new ModeStatus(true, DateTimeOffset.UtcNow, null)
                    : new ModeStatus(false, null, firstError);
            }
        }

        return results;
    }

    private static async Task ExecuteUnderstandCoreAsync<TTarget>(
        object entity,
        UnderstandTarget target,
        byte[]? content,
        CancellationToken ct)
    {
        var options = (target.Source is not null || target.Model is not null)
            ? new ChatOptions { Source = target.Source, Model = target.Model }
            : null;

        TTarget result;
        if (content is { Length: > 0 })
        {
            var mimeType = entity is IStorageObject storageObj && !string.IsNullOrWhiteSpace(storageObj.ContentType)
                ? storageObj.ContentType!
                : "image/jpeg";
            result = await Ai.Understand<TTarget>(content, mimeType, target.Prompt, options, ct).ConfigureAwait(false);
        }
        else
        {
            var scrubbedJson = entity is IEntity iEntity
                ? EntityUnderstandingExtensions.SerializeScrubbed(iEntity)
                : EntityUnderstandingExtensions.SerializeScrubbedObject(entity);
            result = await Ai.Understand<TTarget>(scrubbedJson, target.Prompt, options, ct).ConfigureAwait(false);
        }

        target.Setter?.Invoke(entity, result);
    }

    private static void SetProperty<TEntity>(TEntity entity, string? propertyName, object? value)
    {
        if (propertyName is null || value is null) return;
        var prop = typeof(TEntity).GetProperty(propertyName);
        if (prop?.CanWrite == true)
            prop.SetValue(entity, value);
    }
}
