using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.ComponentModel;
using Koan.Core.Scope;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;

namespace Koan.Data.Core.Scope;

/// <summary>Data-owned multi-grade realization of the host's scope dimensions (Logical, Container, Physical).</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class DataScopePlan(ScopePlan scope) : IScopeRealization
{
    internal const string ManagedPrefix = "__koan_";
    private static readonly ScopeRealizationDescriptor Realization = new(
        "data",
        "multi-grade",
        [
            "direct.reject",
            "entity.delete",
            "entity.instruction-reject",
            "entity.read",
            "entity.write",
            "vector.filtered"
        ]);
    private readonly ConcurrentDictionary<Type, DataSubjectScope> _scopes = new();

    public ScopeRealizationDescriptor ScopeRealization => Realization;

    public DataSubjectScope For(Type entityType) => _scopes.GetOrAdd(
        entityType ?? throw new ArgumentNullException(nameof(entityType)),
        static (type, plan) => new DataSubjectScope(plan.For(type), allowHost: false),
        scope);
}

/// <summary>Compiled multi-grade Data scope obligations for one Entity type.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class DataSubjectScope
{
    internal static DataSubjectScope Empty { get; } = new(ScopePlan.Empty.Untyped, allowHost: true);

    private readonly SubjectScope _scope;
    private readonly bool _allowHost;

    internal DataSubjectScope(SubjectScope scope, bool allowHost)
    {
        _scope = scope;
        _allowHost = allowHost;

        var fields = ImmutableArray.CreateBuilder<DataScopeField>();
        var containers = ImmutableArray.CreateBuilder<ScopeDimension>();
        var physicals = ImmutableArray.CreateBuilder<ScopeDimension>();

        foreach (var dimension in scope.Dimensions)
        {
            switch (dimension.Grade)
            {
                case IsolationGrade.Logical:
                    var storageName = DataScopePlan.ManagedPrefix + dimension.Id;
                    EntityFamilyStorage.EnsureFieldAvailable(storageName, $"Scope dimension '{dimension.Id}'");
                    fields.Add(new DataScopeField(dimension.Id, storageName, typeof(string)));
                    break;
                case IsolationGrade.Container:
                    containers.Add(dimension);
                    break;
                case IsolationGrade.Physical:
                    physicals.Add(dimension);
                    break;
            }
        }

        Fields = fields.ToImmutable();
        ContainerDimensions = containers.ToImmutable();
        PhysicalDimensions = physicals.ToImmutable();
    }

    public bool IsEmpty => Fields.IsEmpty && ContainerDimensions.IsEmpty && PhysicalDimensions.IsEmpty;

    public bool HasLogicalFields => !Fields.IsEmpty;

    public ImmutableArray<DataScopeField> Fields { get; }

    public ImmutableArray<ScopeDimension> ContainerDimensions { get; }

    public ImmutableArray<ScopeDimension> PhysicalDimensions { get; }

    public DataScopeBinding Bind(string operation)
    {
        if (IsEmpty) return DataScopeBinding.Empty;

        var bindings = _scope.Bind(operation);
        if (bindings.IsEmpty) return DataScopeBinding.Empty;

        Dictionary<string, object?>? values = null;
        List<Filter>? filters = null;
        ImmutableArray<(string Id, string Value)>.Builder? containerParticles = null;
        string? physicalSource = null;

        foreach (var binding in bindings)
        {
            switch (binding.Grade)
            {
                case IsolationGrade.Logical:
                    var storageName = DataScopePlan.ManagedPrefix + binding.DimensionId;
                    (values ??= new Dictionary<string, object?>(StringComparer.Ordinal)).Add(storageName, binding.Value);
                    (filters ??= []).Add(Filter.On(
                        FieldPath.Managed(storageName, typeof(string)),
                        FilterOperator.Eq,
                        FilterValue.Of(binding.Value)));
                    break;
                case IsolationGrade.Container:
                    (containerParticles ??= ImmutableArray.CreateBuilder<(string Id, string Value)>())
                        .Add((binding.DimensionId, binding.Value));
                    break;
                case IsolationGrade.Physical:
                    if (physicalSource is not null &&
                        !string.Equals(physicalSource, binding.Value, StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException(
                            $"Multiple Physical scope dimensions bound conflicting sources ('{physicalSource}' and '{binding.Value}') for '{operation}'.");
                    }
                    physicalSource = binding.Value;
                    break;
            }
        }

        var readFilter = filters is null
            ? null
            : filters.Count == 1
                ? filters[0]
                : Filter.All(filters.ToArray());

        return new DataScopeBinding(
            bindings,
            values,
            readFilter,
            containerParticles?.ToImmutable() ?? ImmutableArray<(string Id, string Value)>.Empty,
            physicalSource);
    }

    public ImmutableArray<(string Id, string Value)> BindContainerParticles(string operation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        if (ContainerDimensions.IsEmpty) return [];

        var builder = ImmutableArray.CreateBuilder<(string Id, string Value)>(ContainerDimensions.Length);
        var trimmedOp = operation.Trim();
        foreach (var dimension in ContainerDimensions)
        {
            var value = ReadDimension(dimension, trimmedOp);
            if (value is not null)
                builder.Add((dimension.Id, value));
        }

        return builder.ToImmutable();
    }

    public string? BindPhysicalSource(string operation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        if (PhysicalDimensions.IsEmpty) return null;

        string? source = null;
        var trimmedOp = operation.Trim();
        foreach (var dimension in PhysicalDimensions)
        {
            var value = ReadDimension(dimension, trimmedOp);
            if (value is null) continue;
            if (source is not null && !string.Equals(source, value, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Multiple Physical scope dimensions bound conflicting sources ('{source}' and '{value}') for '{trimmedOp}'.");
            }
            source = value;
        }

        return source;
    }

    private string? ReadDimension(ScopeDimension dimension, string operation)
    {
        var current = dimension.Read();
        switch (current.Kind)
        {
            case ScopeValueKind.Concrete when current.Value is { Length: > 0 } value:
                return value;
            case ScopeValueKind.Host:
                if (_allowHost) return null;
                throw new ScopeRequiredException(dimension.Id, operation, dimension.Correction);
            default:
                if (dimension.IsOptional) return null;
                throw new ScopeRequiredException(dimension.Id, operation, dimension.Correction);
        }
    }
}

/// <summary>One operation's immutable multi-grade scope binding, evaluated exactly once.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class DataScopeBinding
{
    internal static DataScopeBinding Empty { get; } = new(ImmutableArray<ScopeBinding>.Empty, null, null, [], null);

    internal DataScopeBinding(
        ImmutableArray<ScopeBinding> bindings,
        IReadOnlyDictionary<string, object?>? values,
        Filter? readFilter,
        ImmutableArray<(string Id, string Value)> containerParticles,
        string? physicalSource)
    {
        Bindings = bindings;
        Values = values;
        ReadFilter = readFilter;
        ContainerParticles = containerParticles;
        PhysicalSource = physicalSource;
    }

    public ImmutableArray<ScopeBinding> Bindings { get; }

    public bool IsEmpty => Values is null && ContainerParticles.IsEmpty && PhysicalSource is null;

    public bool HasLogicalValues => Values is not null;

    public IReadOnlyDictionary<string, object?>? Values { get; }

    public Filter? ReadFilter { get; }

    public ImmutableArray<(string Id, string Value)> ContainerParticles { get; }

    public string? PhysicalSource { get; }
}

/// <summary>One Data-owned physical shared-row field for a logical dimension.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public readonly record struct DataScopeField(string DimensionId, string StorageName, Type ClrType);
