using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Koan.Canon;
using Koan.Data.Abstractions.Annotations;

namespace Koan.Canon.Internal;

/// <summary>
/// Applies declared aggregation policies and emits audit metadata.
/// </summary>
/// <typeparam name="TModel">Canonical entity type.</typeparam>
internal sealed class ReconcileContributor<TModel> : ICanonPipelineContributor<TModel>
    where TModel : CanonEntity, new()
{
    internal const string AuditEntriesContextKey = Infrastructure.Constants.Context.AuditEntries;

    private readonly CanonModelRules _metadata;
    private readonly string _entityType;

    public ReconcileContributor(CanonModelRules metadata)
    {
        _metadata = metadata ?? throw new ArgumentNullException(nameof(metadata));
        _entityType = metadata.ModelType.FullName ?? metadata.ModelType.Name;
    }

    /// <inheritdoc />
    public CanonPipelinePhase Phase => CanonPipelinePhase.Reconcile;

    /// <inheritdoc />
    public ValueTask<CanonizationEvent?> Execute(CanonPipelineContext<TModel> context, CancellationToken cancellationToken)
    {
        if (context is null)
        {
            throw new ArgumentNullException(nameof(context));
        }

        if (_metadata.RulesByProperty.Count == 0 && !_metadata.AuditEnabled)
        {
            return ValueTask.FromResult<CanonizationEvent?>(null);
        }

        context.TryGetItem(DefaultMatchingContributor<TModel>.ExistingEntityContextKey, out TModel? existingEntity);
        context.TryGetItem(DefaultMatchingContributor<TModel>.ExistingMetadataContextKey, out CanonMetadata? existingMetadata);
        context.TryGetItem(DefaultMatchingContributor<TModel>.ArrivalTokenContextKey, out string? arrivalToken);

        arrivalToken ??= context.Entity.Id;

        var auditEntries = _metadata.AuditEnabled ? new List<CanonAuditEntry>() : null;
        var now = DateTimeOffset.UtcNow;

        foreach (var pair in _metadata.RulesByProperty)
        {
            var property = pair.Key;
            var descriptor = pair.Value;
            var policy = descriptor.Kind;

            // Policy application writes through reflection; a declared-but-unwritable property
            // (get-only, private setter surfaced publicly) must be skipped, not crashed on.
            if (!property.CanWrite || property.GetSetMethod(nonPublic: true) is null) continue;

            var isClassified = property.IsDefined(typeof(ClassifiedAttribute), inherit: true);
            var incomingValue = property.GetValue(context.Entity);
            var existingValue = existingEntity is not null ? property.GetValue(existingEntity) : null;
            var existingFootprint = existingMetadata?.PropertyFootprints.GetValueOrDefault(property.Name);

            var evaluation = EvaluatePolicy(descriptor, incomingValue, existingValue, existingFootprint, now, arrivalToken, context.Metadata.Origin);
            var formattedIncoming = FormatEvidenceValue(incomingValue, isClassified);
            var formattedExisting = FormatEvidenceValue(existingValue, isClassified);
            var formattedSelected = FormatEvidenceValue(evaluation.SelectedValue, isClassified);
            evaluation.Evidence["incoming"] = formattedIncoming;
            evaluation.Evidence["existing"] = formattedExisting;
            evaluation.Evidence["selected"] = formattedSelected;

            property.SetValue(context.Entity, evaluation.SelectedValue);

            var footprint = new CanonPropertyFootprint
            {
                Property = property.Name,
                SourceKey = evaluation.SourceKey,
                ArrivalToken = evaluation.ArrivalToken,
                ArrivedAt = evaluation.ArrivalAt,
                Value = formattedSelected,
                Policy = policy.ToString(),
                Evidence = new Dictionary<string, string?>(evaluation.Evidence, StringComparer.OrdinalIgnoreCase)
            };
            context.Metadata.PropertyFootprints[property.Name] = footprint;

            var policySnapshot = new ReconcileDecision
            {
                Policy = $"{property.Name}:{policy}",
                Outcome = evaluation.Outcome,
                AppliedAt = evaluation.ArrivalAt,
                Evidence = new Dictionary<string, string?>(evaluation.Evidence, StringComparer.OrdinalIgnoreCase)
            };
            context.Metadata.RecordDecision(policySnapshot);

            if (_metadata.AuditEnabled && auditEntries is not null)
            {
                auditEntries.Add(new CanonAuditEntry
                {
                    CanonicalId = context.Metadata.CanonicalId ?? context.Entity.Id,
                    EntityType = _entityType,
                    Property = property.Name,
                    PreviousValue = formattedExisting,
                    CurrentValue = formattedSelected,
                    Policy = policy.ToString(),
                    Source = evaluation.SourceKey,
                    ArrivalToken = evaluation.ArrivalToken,
                    OccurredAt = evaluation.ArrivalAt,
                    Evidence = new Dictionary<string, string?>(evaluation.Evidence, StringComparer.OrdinalIgnoreCase)
                });
            }
        }

        if (auditEntries is { Count: > 0 })
        {
            context.SetItem(AuditEntriesContextKey, auditEntries);
        }

        return ValueTask.FromResult<CanonizationEvent?>(null);
    }

    private static PolicyEvaluationResult EvaluatePolicy(
        ReconcileRule descriptor,
        object? incomingValue,
        object? existingValue,
        CanonPropertyFootprint? existingFootprint,
        DateTimeOffset now,
        string arrivalToken,
        string? sourceKey)
    {
        return descriptor.Kind switch
        {
            Keep.From => EvaluateFrom(descriptor, incomingValue, existingValue, existingFootprint, now, arrivalToken, sourceKey),
            _ => EvaluateSimplePolicy(descriptor.Kind, incomingValue, existingValue, existingFootprint, now, arrivalToken, sourceKey)
        };
    }

    private static PolicyEvaluationResult EvaluateSimplePolicy(
        Keep policy,
        object? incomingValue,
        object? existingValue,
        CanonPropertyFootprint? existingFootprint,
        DateTimeOffset now,
        string arrivalToken,
        string? sourceKey)
    {
        return policy switch
        {
            Keep.First => EvaluateFirst(incomingValue, existingValue, existingFootprint, now, arrivalToken, sourceKey),
            Keep.Latest => EvaluateLatest(incomingValue, existingValue, existingFootprint, now, arrivalToken, sourceKey),
            Keep.Min => EvaluateMinMax(incomingValue, existingValue, existingFootprint, now, arrivalToken, sourceKey, preferMin: true),
            Keep.Max => EvaluateMinMax(incomingValue, existingValue, existingFootprint, now, arrivalToken, sourceKey, preferMin: false),
            _ => throw new InvalidOperationException($"Policy '{policy}' is not supported as a fallback.")
        };
    }

    private static PolicyEvaluationResult EvaluateFrom(
        ReconcileRule descriptor,
        object? incomingValue,
        object? existingValue,
        CanonPropertyFootprint? existingFootprint,
        DateTimeOffset now,
        string arrivalToken,
        string? sourceKey)
    {
        var authoritativeIncoming = descriptor.IsAuthoritativeSource(sourceKey);
        var authoritativeExisting = existingFootprint is not null && descriptor.IsAuthoritativeSource(existingFootprint.SourceKey);

        if (authoritativeIncoming)
        {
            var result = PolicyEvaluationResult.FromIncoming(incomingValue, now, arrivalToken, sourceKey);
            result.Evidence["authority"] = "incoming";
            return result;
        }

        if (authoritativeExisting)
        {
            var result = PolicyEvaluationResult.FromExisting(existingValue, existingFootprint);
            result.Evidence["authority"] = "existing";
            return result;
        }

        var fallbackResult = EvaluateSimplePolicy(descriptor.Fallback, incomingValue, existingValue, existingFootprint, now, arrivalToken, sourceKey);
        fallbackResult.Evidence["authority"] = "fallback";
        fallbackResult.Evidence["fallbackPolicy"] = descriptor.Fallback.ToString();
        return fallbackResult;
    }

    private static PolicyEvaluationResult EvaluateFirst(object? incomingValue, object? existingValue, CanonPropertyFootprint? footprint, DateTimeOffset now, string arrivalToken, string? sourceKey)
    {
        if (existingValue is not null)
        {
            return PolicyEvaluationResult.FromExisting(existingValue, footprint);
        }

        return PolicyEvaluationResult.FromIncoming(incomingValue, now, arrivalToken, sourceKey);
    }

    private static PolicyEvaluationResult EvaluateLatest(object? incomingValue, object? existingValue, CanonPropertyFootprint? footprint, DateTimeOffset now, string arrivalToken, string? sourceKey)
    {
        var previousTimestamp = footprint?.ArrivedAt ?? DateTimeOffset.MinValue;
        var previousToken = footprint?.ArrivalToken ?? "";

        if (incomingValue is null && existingValue is null)
        {
            return PolicyEvaluationResult.FromExisting(null, footprint);
        }

        if (incomingValue is null)
        {
            return PolicyEvaluationResult.FromExisting(existingValue, footprint);
        }

        if (existingValue is null)
        {
            return PolicyEvaluationResult.FromIncoming(incomingValue, now, arrivalToken, sourceKey);
        }

        if (previousTimestamp > now)
        {
            return PolicyEvaluationResult.FromExisting(existingValue, footprint);
        }

        if (previousTimestamp == now && string.Compare(previousToken, arrivalToken, StringComparison.Ordinal) >= 0)
        {
            return PolicyEvaluationResult.FromExisting(existingValue, footprint);
        }

        return PolicyEvaluationResult.FromIncoming(incomingValue, now, arrivalToken, sourceKey);
    }

    private static PolicyEvaluationResult EvaluateMinMax(
        object? incomingValue,
        object? existingValue,
        CanonPropertyFootprint? footprint,
        DateTimeOffset now,
        string arrivalToken,
        string? sourceKey,
        bool preferMin)
    {
        if (incomingValue is null && existingValue is null)
        {
            return PolicyEvaluationResult.FromExisting(null, footprint);
        }

        if (incomingValue is null)
        {
            return PolicyEvaluationResult.FromExisting(existingValue, footprint);
        }

        if (existingValue is null)
        {
            return PolicyEvaluationResult.FromIncoming(incomingValue, now, arrivalToken, sourceKey);
        }

        var comparison = CompareValues(incomingValue, existingValue);
        var takeIncoming = preferMin ? comparison <= 0 : comparison >= 0;
        return takeIncoming
            ? PolicyEvaluationResult.FromIncoming(incomingValue, now, arrivalToken, sourceKey)
            : PolicyEvaluationResult.FromExisting(existingValue, footprint);
    }

    private static int CompareValues(object left, object right)
    {
        if (left.GetType() != right.GetType())
        {
            throw new InvalidOperationException($"Cannot compare values of type '{left.GetType().Name}' and '{right.GetType().Name}'.");
        }

        return left switch
        {
            IComparable comparable => comparable.CompareTo(right),
            _ => throw new InvalidOperationException($"Type '{left.GetType().Name}' does not implement IComparable and cannot be used with Min/Max policies.")
        };
    }

    private static string? FormatEvidenceValue(object? value, bool isClassified)
    {
        var formatted = FormatValue(value);
        return isClassified && formatted is not null ? "[REDACTED]" : formatted;
    }

    private static string? FormatValue(object? value)
    {
        if (value is null)
        {
            return null;
        }

        return value switch
        {
            DateTime dateTime => dateTime.ToString("O", CultureInfo.InvariantCulture),
            DateTimeOffset dateTimeOffset => dateTimeOffset.ToString("O", CultureInfo.InvariantCulture),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString()
        };
    }

    private readonly struct PolicyEvaluationResult
    {
        private PolicyEvaluationResult(object? selectedValue, string outcome, string? sourceKey, string arrivalToken, DateTimeOffset arrivalAt, Dictionary<string, string?> evidence)
        {
            SelectedValue = selectedValue;
            Outcome = outcome;
            SourceKey = sourceKey;
            ArrivalToken = arrivalToken;
            ArrivalAt = arrivalAt;
            Evidence = evidence;
        }

        public object? SelectedValue { get; }
        public string Outcome { get; }
        public string? SourceKey { get; }
        public string ArrivalToken { get; }
        public DateTimeOffset ArrivalAt { get; }
        public Dictionary<string, string?> Evidence { get; }

        public static PolicyEvaluationResult FromIncoming(object? value, DateTimeOffset arrivalAt, string arrivalToken, string? sourceKey)
        {
            var evidence = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["winner"] = "incoming",
                ["arrivalToken"] = arrivalToken
            };

            return new PolicyEvaluationResult(value, "incoming", sourceKey, arrivalToken, arrivalAt, evidence);
        }

        public static PolicyEvaluationResult FromExisting(object? value, CanonPropertyFootprint? footprint)
        {
            var evidence = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["winner"] = "existing"
            };

            if (footprint is not null)
            {
                evidence["arrivalToken"] = footprint.ArrivalToken;
            }

            return new PolicyEvaluationResult(value, "existing", footprint?.SourceKey, footprint?.ArrivalToken ?? "", footprint?.ArrivedAt ?? DateTimeOffset.MinValue, evidence);
        }
    }
}
