using System.Globalization;
using System.Reflection;
using Koan.Core.Diagnostics;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core.Model;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Core.Relationships;

internal sealed class RelationshipQueryExecutor(IServiceProvider services) : IRelationshipQueryExecutor
{
    public async Task<RelationshipQueryResult<TChild, TKey>> LoadChildren<TParent, TChild, TKey>(
        IReadOnlyCollection<TKey> parentIds,
        string referenceProperty,
        Filter? additionalFilter = null,
        RelationshipQueryPolicy? policy = null,
        string? correlationId = null,
        CancellationToken ct = default)
        where TParent : class, IEntity<TKey>
        where TChild : class, IEntity<TKey>
        where TKey : notnull
    {
        var result = await LoadChildren<TParent, TKey, TChild, TKey>(
            parentIds,
            referenceProperty,
            additionalFilter,
            policy,
            correlationId,
            ct).ConfigureAwait(false);
        return new RelationshipQueryResult<TChild, TKey>(result.ByParent, result.Decision)
        {
            ReadEvidence = result.ReadEvidence
        };
    }

    public async Task<RelationshipQueryResult<TParentKey, TChild, TChildKey>> LoadChildren<TParent, TParentKey, TChild, TChildKey>(
        IReadOnlyCollection<TParentKey> parentIds,
        string referenceProperty,
        Filter? additionalFilter = null,
        RelationshipQueryPolicy? policy = null,
        string? correlationId = null,
        CancellationToken ct = default)
        where TParent : class, IEntity<TParentKey>
        where TParentKey : notnull
        where TChild : class, IEntity<TChildKey>
        where TChildKey : notnull
    {
        ArgumentNullException.ThrowIfNull(parentIds);
        ArgumentException.ThrowIfNullOrWhiteSpace(referenceProperty);
        policy ??= RelationshipQueryPolicy.Strict;
        policy.Validate();
        ct.ThrowIfCancellationRequested();

        // A member of the child's table: a public, readable property.
        var property = EntityDescriptor.For<TChild>().Member(referenceProperty)
            ?? throw new ArgumentException(
                $"Relationship reference property '{referenceProperty}' was not found on {typeof(TChild).FullName}, or is not readable.",
                nameof(referenceProperty));

        var ids = parentIds.Distinct().ToArray();
        var provider = AdapterResolver.ResolveDecisionForEntity<TChild>(services, services.GetRequiredService<DataSourceRegistry>()).Adapter;
        var subject = $"relationship:{typeof(TParent).Name}->{typeof(TChild).Name}.{referenceProperty}";
        var correlation = string.IsNullOrWhiteSpace(correlationId) ? subject : correlationId;
        if (ids.Length == 0)
            return new RelationshipQueryResult<TParentKey, TChild, TChildKey>(
                new Dictionary<TParentKey, IReadOnlyList<TChild>>(),
                new RelationshipExecutionDecision(provider, 0, 0, policy.MaxFallbackCandidates));

        var parentDescriptor = EntityDescriptor.For<TParent>();
        var fkEffectiveType = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
        var fkValues = new object?[ids.Length];
        for (var i = 0; i < ids.Length; i++)
            fkValues[i] = CoerceForForeignKey(ids[i], fkEffectiveType);

        var relationshipFilter = fkValues.Length == 1
            ? Filter.Eq(referenceProperty, fkValues[0])
            : Filter.In(referenceProperty, fkValues);
        var filter = additionalFilter is null
            ? relationshipFilter
            : Filter.All(relationshipFilter, additionalFilter);

        // One read through the Entity verb: the read executor places the filter, judges the comparison, bounds the
        // examination by the caller's candidate limit (else its result limit) and loads the rows it returns. Where it
        // judged is the read plan's own fact; this executor decides nothing about the read.
        var cap = policy.MaxFallbackCandidates ?? policy.MaxResults;
        var read = await Data<TChild, TChildKey>
            .QueryWithoutCount(QueryDefinition.All.Where(filter), ct, cap)
            .ConfigureAwait(false);
        if (read.ExceededSafetyLimit)
        {
            if (policy.MaxFallbackCandidates is { } candidateLimit)
                throw Reject<TChild, TChildKey>(provider, subject, correlation, referenceProperty,
                    Infrastructure.Constants.Diagnostics.Reasons.FallbackLimit,
                    $"Narrow the data set, raise the explicit candidate limit above {candidateLimit}, or use native filtering.", candidateLimit);
            throw Reject<TChild, TChildKey>(provider, subject, correlation, referenceProperty,
                Infrastructure.Constants.Diagnostics.Reasons.ResultLimit,
                $"Narrow the relationship or raise its explicit result limit above {policy.MaxResults}.", policy.MaxResults);
        }
        var items = read.Items;
        var readEvidence = read.ReadEvidence;

        if (policy.MaxResults is { } resultLimit && items.Count > resultLimit)
            throw Reject<TChild, TChildKey>(provider, subject, correlation, referenceProperty,
                Infrastructure.Constants.Diagnostics.Reasons.ResultLimit,
                $"Narrow the relationship or raise its explicit result limit above {resultLimit}.", resultLimit);

        var buckets = ids.ToDictionary(id => id, _ => new List<TChild>());
        foreach (var item in items)
        {
            var rawFk = property.Get(item);
            if (rawFk is null) continue;
            var key = rawFk is TParentKey typed ? typed : (TParentKey)parentDescriptor.CoerceKey(rawFk);
            if (buckets.TryGetValue(key, out var bucket))
                bucket.Add(item);
        }
        var grouped = buckets.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<TChild>)pair.Value.ToArray());

        return new RelationshipQueryResult<TParentKey, TChild, TChildKey>(
            grouped,
            new RelationshipExecutionDecision(provider, ids.Length, items.Count, policy.MaxFallbackCandidates)) { ReadEvidence = readEvidence };
    }

    internal static object CoerceForForeignKey(object parentKey, Type fkEffectiveType)
    {
        if (fkEffectiveType.IsInstanceOfType(parentKey)) return parentKey;
        if (fkEffectiveType == typeof(string)) return EntityDescriptor.FormatKey(parentKey) ?? string.Empty;
        if (fkEffectiveType == typeof(Guid))
        {
            if (parentKey is string s && Guid.TryParse(s, out var g)) return g;
        }
        if (fkEffectiveType == typeof(long))
        {
            if (parentKey is int i) return (long)i;
            if (parentKey is short s) return (long)s;
            if (parentKey is string str && long.TryParse(str, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l)) return l;
        }
        if (fkEffectiveType == typeof(int))
        {
            if (parentKey is long l && l is >= int.MinValue and <= int.MaxValue) return (int)l;
            if (parentKey is short s) return (int)s;
            if (parentKey is string str && int.TryParse(str, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i)) return i;
        }
        if (parentKey is IConvertible && fkEffectiveType.IsPrimitive)
            return Convert.ChangeType(parentKey, fkEffectiveType, CultureInfo.InvariantCulture);

        throw new InvalidOperationException(
            $"Parent key of type '{parentKey.GetType().FullName}' cannot be coerced to foreign key type '{fkEffectiveType.FullName}'.");
    }

    private RelationshipQueryRejectedException Reject<TChild, TKey>(
        string provider,
        string subject,
        string correlation,
        string referenceProperty,
        string reason,
        string correction,
        int? limit = null)
        where TChild : class, IEntity<TKey>
        where TKey : notnull
    {
        Record(subject, correlation, KoanFactState.Rejected,
            $"Rejected unsafe relationship execution for {subject["relationship:".Length..]}.", reason, correction);
        return new RelationshipQueryRejectedException(
            subject["relationship:".Length..].Split("->", 2)[0],
            typeof(TChild).Name,
            referenceProperty,
            provider,
            reason,
            correction,
            limit);
    }

    private void Record(
        string subject,
        string correlation,
        KoanFactState state,
        string summary,
        string reason,
        string? correction)
        => services.GetService<IKoanRuntimeFactRecorder>()?.Record(new KoanFactDescriptor(
            Infrastructure.Constants.Diagnostics.Codes.RelationshipExecution,
            KoanFactKind.Capability,
            state,
            subject,
            summary,
            reason,
            correction,
            "Koan.Data.Core.Relationships",
            correlation));
}
