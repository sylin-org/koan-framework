using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using Koan.AI;
using Koan.Data.AI.Attributes;

namespace Koan.Data.AI;

internal sealed record UnderstandTarget(
    Type TargetType,
    string? TargetPropertyName,
    Action<object, object?>? Setter,
    string? Prompt,
    bool Async,
    string? Source,
    string? Model);

/// <summary>
/// Runtime metadata cache for media analysis and <c>[Understand&lt;T&gt;]</c> configuration.
/// Resolves [MediaAnalysis] / [Understand&lt;T&gt;] attributes + convention-detected property mappings.
/// Returns null for types without either attribute (attribute = lifecycle opt-in).
/// Cached per entity type — no per-request reflection cost.
/// </summary>
public sealed class MediaAnalysisMetadata
{
    private static readonly ConcurrentDictionary<Type, MediaAnalysisMetadata?> _cache = new();

    /// <summary>Which analysis modes to perform.</summary>
    public MediaAnalysis Analysis { get; init; }

    /// <summary>Resolved property name for Describe output (vision description).</summary>
    public string? DescriptionProperty { get; init; }

    /// <summary>Resolved property name for OCR text output.</summary>
    public string? OcrTextProperty { get; init; }

    /// <summary>Resolved property name for Transcribe output.</summary>
    public string? TranscriptProperty { get; init; }

    /// <summary>Resolved property name for Classify output.</summary>
    public string? ClassifyProperty { get; init; }

    /// <summary>Resolved property name for structured extraction output.</summary>
    public string? ExtractedDataProperty { get; init; }

    /// <summary>Process asynchronously (default from attribute).</summary>
    public bool Async { get; init; }

    /// <summary>Named prompt from PromptEntry catalog.</summary>
    public string? PromptName { get; init; }

    /// <summary>Schema version — increment triggers re-analysis.</summary>
    public int Version { get; init; }

    internal IReadOnlyList<UnderstandTarget> UnderstandTargets { get; init; } = [];

    /// <summary>
    /// Resolves analysis metadata for the specified entity type.
    /// Returns null if no [MediaAnalysis] or [Understand&lt;T&gt;] attribute is present.
    /// </summary>
    public static MediaAnalysisMetadata? Resolve<TEntity>() where TEntity : class
    {
        return Resolve(typeof(TEntity));
    }

    /// <summary>
    /// Resolves analysis metadata for the specified entity type.
    /// Returns null if no [MediaAnalysis] or [Understand&lt;T&gt;] attribute is present.
    /// </summary>
    public static MediaAnalysisMetadata? Resolve(Type entityType)
    {
        return _cache.GetOrAdd(entityType, BuildMetadata);
    }

    private static MediaAnalysisMetadata? BuildMetadata(Type entityType)
    {
        var attr = entityType.GetCustomAttribute<MediaAnalysisAttribute>();
        var understandTargets = ResolveUnderstandTargets(entityType);
        if (attr is null && understandTargets.Count == 0)
            return null;

        var props = entityType
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead && p.CanWrite)
            .ToList();

        return new MediaAnalysisMetadata
        {
            Analysis = attr?.Analysis ?? MediaAnalysis.None,
            DescriptionProperty = attr is null ? null : ResolveProperty(
                attr.DescriptionProperty, props, typeof(string),
                "AiDescription", "Description", "Summary"),
            OcrTextProperty = attr is null ? null : ResolveProperty(
                attr.OcrTextProperty, props, typeof(string),
                "OcrText", "ExtractedText", "Text"),
            TranscriptProperty = attr is null ? null : ResolveProperty(
                attr.TranscriptProperty, props, typeof(string),
                "Transcript", "Transcription"),
            ClassifyProperty = attr is null ? null : ResolveProperty(
                attr.ClassificationProperty, props, null,
                "Category", "Classification", "MediaType"),
            ExtractedDataProperty = attr is null ? null : ResolveProperty(
                attr.ExtractedDataProperty, props, null,
                "ExtractedData", "Terms", "Analysis"),
            Async = attr?.Async ?? understandTargets.Any(static t => t.Async),
            PromptName = attr?.Prompt,
            Version = attr?.Version ?? 1,
            UnderstandTargets = understandTargets,
        };
    }

    private static IReadOnlyList<UnderstandTarget> ResolveUnderstandTargets(Type entityType)
    {
        var writableProps = entityType
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(static p => p.CanWrite && p.SetMethod is { IsPublic: true } && !IsInitOnly(p.SetMethod))
            .ToList();

        var targets = new List<UnderstandTarget>();
        foreach (var rawAttr in entityType.GetCustomAttributes(inherit: true))
        {
            var attrType = rawAttr.GetType();
            if (!attrType.IsGenericType || attrType.GetGenericTypeDefinition() != typeof(UnderstandAttribute<>))
                continue;

            var targetType = attrType.GetGenericArguments()[0];
            var targetProp = writableProps.FirstOrDefault(p => p.PropertyType == targetType)
                ?? writableProps.FirstOrDefault(p => p.PropertyType.IsAssignableFrom(targetType));

            var setter = targetProp is not null ? CompileSetter(entityType, targetProp) : null;
            var prompt = attrType.GetProperty(nameof(UnderstandAttribute<object>.Prompt))?.GetValue(rawAttr) as string;
            var isAsync = attrType.GetProperty(nameof(UnderstandAttribute<object>.Async))?.GetValue(rawAttr) is bool b && b;
            var source = attrType.GetProperty(nameof(UnderstandAttribute<object>.Source))?.GetValue(rawAttr) as string;
            var model = attrType.GetProperty(nameof(UnderstandAttribute<object>.Model))?.GetValue(rawAttr) as string;

            targets.Add(new UnderstandTarget(targetType, targetProp?.Name, setter, prompt, isAsync, source, model));
        }

        return targets;
    }

    private static bool IsInitOnly(MethodInfo setMethod)
        => setMethod.ReturnParameter
            .GetRequiredCustomModifiers()
            .Contains(typeof(IsExternalInit));

    private static Action<object, object?> CompileSetter(Type entityType, PropertyInfo property)
    {
        var targetParam = Expression.Parameter(typeof(object), "target");
        var valueParam = Expression.Parameter(typeof(object), "value");
        var castTarget = Expression.Convert(targetParam, entityType);
        var castValue = Expression.Convert(valueParam, property.PropertyType);
        var assign = Expression.Assign(Expression.Property(castTarget, property), castValue);
        return Expression.Lambda<Action<object, object?>>(assign, targetParam, valueParam).Compile();
    }

    /// <summary>
    /// Resolves a target property by explicit name or convention detection.
    /// When expectedType is null, any writable property matching a convention name is accepted
    /// (used for Classify where string or enum types are both valid).
    /// </summary>
    private static string? ResolveProperty(
        string? explicitName,
        List<PropertyInfo> props,
        Type? expectedType,
        params string[] conventionNames)
    {
        // Explicit mapping takes priority
        if (explicitName is not null)
        {
            var explicitProp = props.FirstOrDefault(p =>
                string.Equals(p.Name, explicitName, StringComparison.OrdinalIgnoreCase));
            return explicitProp?.Name;
        }

        // Convention detection: first matching property name with compatible type
        foreach (var name in conventionNames)
        {
            var prop = props.FirstOrDefault(p =>
                string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

            if (prop is null) continue;

            // Accept any writable property when expectedType is null (flexible modes like Classify)
            if (expectedType is null || prop.PropertyType == expectedType ||
                Nullable.GetUnderlyingType(prop.PropertyType) == expectedType)
            {
                return prop.Name;
            }
        }

        return null;
    }
}
