using System.Globalization;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core;
using Koan.Data.Relational.Orchestration;

namespace Koan.Data.Relational.Mapping;

/// <summary>
/// What the Columns layout (DATA-0183) bound one Entity to: the table in catalog spelling, its primary key, what each
/// binding can be compared by, and which writes the table refuses. Attached once to a bound
/// <see cref="RelationalBoundModel{TEntity, TKey}"/> before it is published, and never changed.
/// </summary>
internal sealed class RelationalColumnsBinding
{
    public required string Container { get; init; }
    public required IReadOnlyList<string> PrimaryKey { get; init; }
    public required bool KeyGenerated { get; init; }
    public required bool KeyIntegral { get; init; }
    public required IReadOnlyDictionary<string, RelationalColumnTraits> Traits { get; init; }
    public required IReadOnlyList<string> UnmappedColumns { get; init; }
    public required IReadOnlyList<string> RequiredUnmapped { get; init; }
    public required bool HasWritableColumn { get; init; }
    public required IReadOnlyList<SchemaInvestigationFinding> Findings { get; init; }
    public required string Fingerprint { get; init; }

    /// <summary>The Entity's short name, for the corrective texts of 04 sections 6 and 7.</summary>
    public required string Entity { get; init; }

    /// <summary>The source the Entity is bound on.</summary>
    public required string Source { get; init; }

    /// <summary>The provider that answers, for the texts that name it.</summary>
    public required string Provider { get; init; }

    /// <summary>The key property's name.</summary>
    public required string KeyProperty { get; init; }

    /// <summary>The key column, in catalog spelling.</summary>
    public required string KeyColumn { get; init; }

    /// <summary>The properties the Entity's row converter produces; no column binds them (T3b, 03a section 9).</summary>
    public IReadOnlySet<string> ClaimedProperties { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>The row converter the binder accepted (T3b, R18), or <see langword="null"/>.</summary>
    public RelationalRowConverterBinding? Converter { get; init; }

    public bool InsertsRefused => RequiredUnmapped.Count != 0;

    /// <summary>
    /// The F1/F2 refusal for <paramref name="op"/> on <paramref name="binding"/>, or <see langword="null"/> when the
    /// binding's stored form honours it (03b D12). A binding with no traits (a member nested inside a JSON column)
    /// honours nothing but <see cref="FilterOperator.Exists"/>.
    /// </summary>
    public string? RefuseOperator(MappingBindingPlan binding, FilterOperator op)
    {
        ArgumentNullException.ThrowIfNull(binding);
        Traits.TryGetValue(binding.Id, out var traits);
        // Exists asks for SQL NULL, which a declared null token is not (T3b, [Stored(Null = ...)]).
        if (op == FilterOperator.Exists)
            return traits is { NullComparable: false } ? FilterUnsupported(binding, traits, op) : null;
        var refused = op switch
        {
            FilterOperator.Eq or FilterOperator.Ne or FilterOperator.In or FilterOperator.Nin =>
                traits is not { Equatable: true },
            FilterOperator.Gt or FilterOperator.Gte or FilterOperator.Lt or FilterOperator.Lte =>
                traits is not { Rangeable: true },
            // A trimmed binding keeps a prefix match although padding breaks equality (T3b, [Stored(Trim = true)]).
            FilterOperator.StartsWith =>
                traits is not ({ Equatable: true } or { PrefixMatchable: true }) ||
                traits.Family != RelationalColumnFamily.Text,
            FilterOperator.EndsWith or FilterOperator.Contains =>
                traits is not { Equatable: true, Family: RelationalColumnFamily.Text },
            FilterOperator.Has or FilterOperator.HasAny or FilterOperator.HasAll or FilterOperator.HasNone or
                FilterOperator.Size or FilterOperator.HasContains =>
                traits is not { CollectionQueryable: true },
            _ => true
        };
        if (!refused) return null;
        if (op is FilterOperator.Has or FilterOperator.HasAny or FilterOperator.HasAll or FilterOperator.HasNone or
            FilterOperator.Size or FilterOperator.HasContains)
            return $"{SchemaInvestigationCodes.CollectionFilterUnsupported}: {Entity}.{PropertyOf(binding)} is stored as " +
                   $"JSON text that {Provider} cannot query. Filter in memory after Query().";
        return FilterUnsupported(binding, traits, op);
    }

    /// <summary>
    /// <see cref="RefuseOperator(MappingBindingPlan, FilterOperator)"/>, and F1 for a comparison with null
    /// (<c>Eq null</c>, <c>Ne null</c>, a null member of <c>In</c>/<c>Nin</c>) on a binding whose declared null token is
    /// not SQL NULL (T3b, <c>[Stored(Null = ...)]</c>).
    /// </summary>
    public string? RefuseOperator(MappingBindingPlan binding, FilterOperator op, FilterValue value)
    {
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentNullException.ThrowIfNull(value);
        return RefuseOperator(binding, op, ComparesWithNull(op, value));
    }

    public string? RefuseOperator(MappingBindingPlan binding, FilterOperator op, bool comparesWithNull)
    {
        ArgumentNullException.ThrowIfNull(binding);
        if (comparesWithNull &&
            Traits.TryGetValue(binding.Id, out var traits) && traits is { NullComparable: false })
            return FilterUnsupported(binding, traits, op);
        return RefuseOperator(binding, op);
    }

    private static bool ComparesWithNull(FilterOperator op, FilterValue value) => op switch
    {
        FilterOperator.Eq or FilterOperator.Ne => value is FilterValue.None or FilterValue.Scalar { Value: null },
        FilterOperator.In or FilterOperator.Nin => value is FilterValue.Set set && set.Values.Any(static member => member is null),
        _ => false
    };

    private string FilterUnsupported(MappingBindingPlan binding, RelationalColumnTraits? traits, FilterOperator op) =>
        $"{SchemaInvestigationCodes.FilterUnsupported}: {Entity}.{PropertyOf(binding)} is " +
        $"{RelationalColumnNames.FriendlyName(binding.LogicalType)} stored as {StoredAs(binding, traits)} in {Container}; " +
        $"{op} cannot be honoured in the store (its stored form does not compare like the value). " +
        "Filter in memory after Query(), or store the column as a native type.";

    /// <summary>
    /// The F6 refusal when the first member of <paramref name="field"/> is a property the row converter claims (T3b,
    /// 03b M.6), or <see langword="null"/>. Raised before <c>Mapping.Use</c>, so no SQL is written and no row is read.
    /// </summary>
    public string? RefuseField(FieldPath field)
    {
        ArgumentNullException.ThrowIfNull(field);
        return field.Segments.Count == 0 ? null : RefuseMember(field.Segments[0]);
    }

    /// <summary>The F6 refusal when <paramref name="member"/> (a first member) is claimed by the row converter, or <see langword="null"/>.</summary>
    public string? RefuseMember(string member)
    {
        ArgumentNullException.ThrowIfNull(member);
        if (!ClaimedProperties.Contains(member)) return null;
        var converter = Converter?.ConverterType.Name ?? RelationalColumnNames.RuleConverter;
        return $"{SchemaInvestigationCodes.ConverterClaimedQuery}: {Entity}.{member} is produced by row converter " +
               $"{converter}, so the store cannot filter, sort or aggregate it. Query a declared column instead; Koan " +
               "never loads the table to answer this.";
    }

    /// <summary>The F3 refusal for <paramref name="kind"/> over <paramref name="binding"/>, or <see langword="null"/>.</summary>
    public string? RefuseAggregate(MappingBindingPlan binding, ScalarAggregateKind kind)
    {
        ArgumentNullException.ThrowIfNull(binding);
        Traits.TryGetValue(binding.Id, out var traits);
        var allowed = kind is ScalarAggregateKind.Sum or ScalarAggregateKind.Average
            ? traits is { Aggregable: true }
            : traits is { Orderable: true };
        if (allowed) return null;
        return $"{SchemaInvestigationCodes.AggregateUnsupported}: {kind} over {Entity}.{PropertyOf(binding)} " +
               $"({RelationalColumnNames.FriendlyName(binding.LogicalType)} stored as {StoredAs(binding, traits)}) " +
               "cannot be computed by the store faithfully. Aggregate in memory.";
    }

    /// <summary>W1: a default integral key on a key column the store does not generate.</summary>
    public string DefaultKey(object? value)
    {
        var shown = FormatKey(value);
        return $"{SchemaInvestigationCodes.DefaultKey}: {Entity}.{KeyProperty} is {shown} and key column {KeyColumn} of " +
               $"{Container} is not store-generated, so Koan would insert an explicit {shown}. Assign the key before saving.";
    }

    /// <summary>W2: an update in place under a store-generated key found no row.</summary>
    public string GeneratedKeyAbsent(object? id) =>
        $"{SchemaInvestigationCodes.GeneratedKeyAbsent}: {Entity} {FormatKey(id)} does not exist in {Container}, and key " +
        $"column {KeyColumn} is store-generated; Koan never inserts an explicit identity. Save a new {Entity} with a " +
        "default key to insert one.";

    /// <summary>W3: an insert is needed and the table has unmapped NOT NULL columns without a default.</summary>
    public string UnmappedRequired(object? id)
    {
        var subject = id is null ? Entity : $"{Entity} {FormatKey(id)}";
        return $"{SchemaInvestigationCodes.UnmappedRequiredColumn}: {Container} has NOT NULL column(s) " +
               $"[{string.Join(", ", RequiredUnmapped)}] with no default and no property on {Entity}, so Koan cannot " +
               $"insert {subject}; it can only update existing rows. Map the column(s) with [Column(...)], or give them " +
               "a DEFAULT in the database.";
    }

    /// <summary>W4: an insert with an explicit key into a store-generated key column.</summary>
    public string GeneratedKeyExplicit() =>
        $"{SchemaInvestigationCodes.GeneratedKeyExplicit}: key column {KeyColumn} of {Container} is store-generated; " +
        $"insert {Entity} with a default key and read the generated one back.";

    /// <summary>W5: fast removal on a table Koan does not own.</summary>
    public string FastRemoveRefused() =>
        $"{SchemaInvestigationCodes.FastRemoveRefused}: fast removal would bypass triggers and reset identity on " +
        $"{Container}, a table Koan does not own. Use RemoveAll() (row-by-row DELETE).";

    /// <summary>W6: no mapped column is writable, so Save cannot change a row.</summary>
    public string NoWritableColumn() => NoWritableColumnText(Entity, Container);

    /// <summary>The W6 text, shared with the <c>ReplaceCore</c> guard, which also serves plans without a binding.</summary>
    public static string NoWritableColumnText(string entity, string container) =>
        $"{SchemaInvestigationCodes.NoWritableColumn}: {entity} has no writable column in {container} (every mapped " +
        "column is the key, store-computed or read-only), so Save cannot change a row. Declare " +
        $"[Storage(ReadOnly = true)] on {entity}, or map a writable column.";

    private static string PropertyOf(MappingBindingPlan binding) => binding.LogicalPath.ToString();

    private static string StoredAs(MappingBindingPlan binding, RelationalColumnTraits? traits) =>
        traits is null
            ? $"part of JSON column {binding.PhysicalPath.Name}"
            : RelationalColumnNames.NativeOrFamily(traits.NativeType, traits.Family);

    private static string FormatKey(object? value) => value switch
    {
        null => "null",
        string text => $"\"{text}\"",
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty
    };
}

/// <summary>What one binding of a Columns plan can be compared by in the store (03a section 7).</summary>
internal sealed record RelationalColumnTraits(
    string Column, RelationalColumnFamily Family,
    bool Equatable, bool Rangeable, bool Orderable, bool Aggregable, bool CollectionQueryable,
    string? Caveat)
{
    /// <summary>The store's own spelling of the column type, when the catalog gave one.</summary>
    public string? NativeType { get; init; }

    /// <summary>Whether a comparison with null means what it says; false under <c>[Stored(Null = ...)]</c> (T3b).</summary>
    public bool NullComparable { get; init; } = true;

    /// <summary>Whether StartsWith pushes down although equality does not; true under <c>[Stored(Trim = true)]</c> (T3b).</summary>
    public bool PrefixMatchable { get; init; }
}
