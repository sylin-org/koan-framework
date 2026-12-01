using System.Globalization;
using System.Text;
using Koan.Data.Relational.Orchestration;

namespace Koan.Data.Relational.Mapping;

/// <summary>
/// How the Columns layout (DATA-0183) matches a property name to a column the catalog reports, and how it names
/// what it found: the fold, the three name tiers, the rule words a report carries, and the suggestions an
/// investigation offers for a column no property binds.
/// </summary>
internal static class RelationalColumnNames
{
    /// <summary>Rule word: the column a <c>[Column]</c> or property <c>[StorageName]</c> declares.</summary>
    internal const string RuleDeclared = "declared";

    /// <summary>Rule word: the column spelled exactly like the property.</summary>
    internal const string RuleExact = "exact";

    /// <summary>Rule word: the column spelled like the property apart from letter case.</summary>
    internal const string RuleCase = "case";

    /// <summary>Rule word: the column equal to the property under the snake/Pascal fold.</summary>
    internal const string RuleFold = "fold";

    /// <summary>Rule word: the column a <c>[RenamedFrom]</c> prior name resolves to.</summary>
    internal const string RuleRenamedFrom = "renamed-from";

    /// <summary>Rule word: the key bound to the catalog's single-column primary key.</summary>
    internal const string RulePrimaryKey = "primary-key";

    /// <summary>Rule word: a property the Entity's row converter produces (<c>[RowConverter&lt;T&gt;]</c>, T3b).</summary>
    internal const string RuleConverter = "converter";

    /// <summary>Encoding word: no codec, the value reaches the driver untouched.</summary>
    internal const string EncodingDriver = "driver";

    /// <summary>How many nearest unclaimed columns an unresolved property's correction names.</summary>
    internal const int NearestCount = 3;

    private const string JsonSuggestionComment = "// JSON: replace string with a class to bind it structurally";
    private const string GeneratedKeyComment = "// key is store-generated";
    private const string ColumnPrefix = "Column";

    private static readonly string[] IntNativeTypes = ["int", "integer", "int4"];
    private static readonly string[] ShortNativeTypes = ["smallint", "int2"];
    private static readonly char[] Separators = ['_', '-', ' '];

    /// <summary>Which tier decided a name match.</summary>
    internal enum Tier
    {
        None = 0,
        Exact = 1,
        Case = 2,
        Fold = 3
    }

    /// <summary>The name with underscores and spaces removed, lower-cased invariantly.</summary>
    internal static string Fold(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var builder = new StringBuilder(name.Length);
        foreach (var character in name)
            if (character is not '_' and not ' ') builder.Append(character);
        return builder.ToString().ToLowerInvariant();
    }

    /// <summary>
    /// The first tier (Ordinal, then OrdinalIgnoreCase, then the fold) with at least one candidate among
    /// <paramref name="columns"/>; two or more candidates at that tier are ambiguous and the caller refuses.
    /// </summary>
    internal static (Tier Tier, IReadOnlyList<string> Matches) Match(string name, IReadOnlyList<string> columns, bool foldOnly = false)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(columns);
        if (!foldOnly)
        {
            var exact = columns.Where(column => string.Equals(column, name, StringComparison.Ordinal)).ToArray();
            if (exact.Length != 0) return (Tier.Exact, exact);
            var cased = columns.Where(column => string.Equals(column, name, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (cased.Length != 0) return (Tier.Case, cased);
        }

        var folded = Fold(name);
        var fold = columns.Where(column => string.Equals(Fold(column), folded, StringComparison.Ordinal)).ToArray();
        return fold.Length != 0 ? (Tier.Fold, fold) : (Tier.None, []);
    }

    /// <summary>The rule word a tier reports.</summary>
    internal static string RuleOf(Tier tier) => tier switch
    {
        Tier.Exact => RuleExact,
        Tier.Case => RuleCase,
        Tier.Fold => RuleFold,
        _ => throw new ArgumentOutOfRangeException(nameof(tier), tier, "A rule needs a matching tier.")
    };

    /// <summary>
    /// Up to <paramref name="count"/> columns nearest to <paramref name="name"/> by edit distance over the fold, in
    /// catalog order among equals.
    /// </summary>
    internal static IReadOnlyList<string> Nearest(string name, IReadOnlyList<string> columns, int count)
    {
        var folded = Fold(name);
        return columns
            .Select((column, index) => (Column: column, Index: index, Distance: Distance(folded, Fold(column))))
            .OrderBy(static item => item.Distance)
            .ThenBy(static item => item.Index)
            .Take(count)
            .Select(static item => item.Column)
            .ToArray();
    }

    /// <summary>The property name an investigation suggests for a column (05 section 4).</summary>
    internal static string SuggestPropertyName(string column)
    {
        ArgumentNullException.ThrowIfNull(column);
        var parts = column.Split(Separators, StringSplitOptions.RemoveEmptyEntries);
        string name;
        if (parts.Length > 1)
        {
            name = string.Concat(parts.Select(static part => IsAllUpper(part)
                ? Capitalize(part.ToLowerInvariant())
                : Capitalize(part)));
        }
        else
        {
            var single = parts.Length == 1 ? parts[0] : column;
            name = IsAllUpper(single) || IsAllLower(single)
                ? Capitalize(single.ToLowerInvariant())
                : Capitalize(single);
        }

        if (name.Length == 0 || !char.IsLetter(name[0]) && name[0] != '_')
            name = ColumnPrefix + name;
        return name;
    }

    /// <summary>The CLR type an investigation suggests for a column of this family (05 section 4).</summary>
    internal static string SuggestClrType(RelationalColumnFamily family, string? nativeType) => family switch
    {
        RelationalColumnFamily.Text => "string",
        RelationalColumnFamily.Integer => IsNative(nativeType, IntNativeTypes) ? "int"
            : IsNative(nativeType, ShortNativeTypes) ? "short"
            : "long",
        RelationalColumnFamily.Real => "double",
        RelationalColumnFamily.Decimal => "decimal",
        RelationalColumnFamily.Boolean => "bool",
        RelationalColumnFamily.Binary => "byte[]",
        RelationalColumnFamily.Uuid => "Guid",
        RelationalColumnFamily.Date => "DateOnly",
        RelationalColumnFamily.Time => "TimeOnly",
        RelationalColumnFamily.Timestamp => "DateTime",
        RelationalColumnFamily.TimestampTz => "DateTimeOffset",
        RelationalColumnFamily.Interval => "TimeSpan",
        _ => "string"
    };

    /// <summary>One suggested property line for a column no property binds (05 section 4).</summary>
    internal static string SuggestPropertyLine(string column, RelationalColumnState state)
    {
        var name = SuggestPropertyName(column);
        var type = SuggestClrType(state.Family, state.NativeType);
        var reference = type is "string" or "byte[]";
        var declaration = state.Nullable ? $"{type}?" : type;
        var attribute = string.Equals(Fold(name), Fold(column), StringComparison.Ordinal)
            ? string.Empty
            : $"[Column(\"{column}\")] ";
        var initializer = !state.Nullable && reference
            ? type == "string" ? " = \"\";" : " = [];"
            : string.Empty;
        var comment = state.Family == RelationalColumnFamily.Json ? " " + JsonSuggestionComment : string.Empty;
        return $"{attribute}public {declaration} {name} {{ get; set; }}{initializer}{comment}";
    }

    /// <summary>The Entity source an investigation suggests for a flat table (05 section 4).</summary>
    internal static string SuggestEntitySource(
        string entityName,
        string table,
        RelationalTableShape catalog,
        IReadOnlyCollection<string> keyColumns)
    {
        var key = keyColumns.Count == 1 && catalog.Columns.TryGetValue(keyColumns.First(), out var keyState)
            ? keyState
            : null;
        var baseType = key?.Family switch
        {
            RelationalColumnFamily.Integer => IsNative(key.NativeType, IntNativeTypes) ? "Entity<int>" : "Entity<long>",
            RelationalColumnFamily.Uuid => "Entity<Guid>",
            _ => "Entity"
        };
        var source = new StringBuilder()
            .Append("using System.ComponentModel.DataAnnotations.Schema;").Append('\n')
            .Append("using Koan.Data.Abstractions.Annotations;").Append('\n')
            .Append('\n')
            .Append(CultureInfo.InvariantCulture, $"[Storage(Name = \"{table}\", Layout = StorageLayout.Columns)]").Append('\n')
            .Append(CultureInfo.InvariantCulture, $"public class {entityName} : {baseType}")
            .Append(key?.IsGenerated == true ? "   " + GeneratedKeyComment : string.Empty).Append('\n')
            .Append('{').Append('\n');
        foreach (var (column, state) in catalog.Columns)
        {
            if (keyColumns.Contains(column, StringComparer.Ordinal)) continue;
            source.Append("    ").Append(SuggestPropertyLine(column, state ?? new RelationalColumnState(column, Nullable: true)))
                .Append('\n');
        }
        return source.Append('}').Append('\n').ToString();
    }

    /// <summary>A readable C# spelling of a CLR type for messages and reports (<c>int?</c>, <c>List&lt;string&gt;</c>).</summary>
    internal static string FriendlyName(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (Nullable.GetUnderlyingType(type) is { } underlying) return FriendlyName(underlying) + "?";
        if (type.IsArray) return FriendlyName(type.GetElementType()!) + "[]";
        if (type == typeof(string)) return "string";
        if (type == typeof(bool)) return "bool";
        if (type == typeof(byte)) return "byte";
        if (type == typeof(sbyte)) return "sbyte";
        if (type == typeof(short)) return "short";
        if (type == typeof(ushort)) return "ushort";
        if (type == typeof(int)) return "int";
        if (type == typeof(uint)) return "uint";
        if (type == typeof(long)) return "long";
        if (type == typeof(ulong)) return "ulong";
        if (type == typeof(float)) return "float";
        if (type == typeof(double)) return "double";
        if (type == typeof(decimal)) return "decimal";
        if (type == typeof(char)) return "char";
        if (type == typeof(object)) return "object";
        if (!type.IsGenericType) return type.Name;
        var name = type.Name;
        var tick = name.IndexOf('`', StringComparison.Ordinal);
        if (tick > 0) name = name[..tick];
        return $"{name}<{string.Join(", ", type.GetGenericArguments().Select(FriendlyName))}>";
    }

    /// <summary>A column's native type, else its family, for messages (<c>{N}</c> in 04 section 2).</summary>
    internal static string NativeOrFamily(string? nativeType, RelationalColumnFamily family) =>
        string.IsNullOrWhiteSpace(nativeType) ? family.ToString() : nativeType;

    private static bool IsNative(string? nativeType, string[] names) =>
        nativeType is not null && names.Any(name => string.Equals(name, nativeType.Trim(), StringComparison.OrdinalIgnoreCase));

    private static bool IsAllUpper(string value) =>
        value.Any(char.IsLetter) && value.Where(char.IsLetter).All(char.IsUpper);

    private static bool IsAllLower(string value) =>
        value.Any(char.IsLetter) && value.Where(char.IsLetter).All(char.IsLower);

    private static string Capitalize(string value) =>
        value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value[1..];

    private static int Distance(string left, string right)
    {
        var previous = new int[right.Length + 1];
        var current = new int[right.Length + 1];
        for (var j = 0; j <= right.Length; j++) previous[j] = j;
        for (var i = 1; i <= left.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= right.Length; j++)
            {
                var cost = left[i - 1] == right[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
            }
            (previous, current) = (current, previous);
        }
        return previous[right.Length];
    }
}
