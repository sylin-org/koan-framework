using System.Diagnostics.CodeAnalysis;

namespace Koan.Data.Abstractions.Annotations;

/// <summary>How a column Koan did not write encodes this property's value (DATA-0183). Honoured by the Columns layout;
/// inert on the Document layout. A declaration replaces the automatic codec choice for the property; the combination
/// rules and the column families each encoding accepts are checked when the plan binds.</summary>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class StoredAttribute : Attribute, IEntityDeclaration
{
    /// <summary>The stored token for <see langword="true"/>. Declared together with <see cref="False"/>, on a bool only.</summary>
    public string? True { get; init; }

    /// <summary>The stored token for <see langword="false"/>. Declared together with <see cref="True"/>, on a bool only.</summary>
    public string? False { get; init; }

    /// <summary>The invariant-culture date/time format of a text column, or of a digits-only integer column.</summary>
    public string? Format { get; init; }

    /// <summary>The integral epoch unit of an integer column holding a DateTime (UTC) or a DateTimeOffset.</summary>
    public StoredEpoch Epoch { get; init; }

    /// <summary>How the column stores an enum.</summary>
    public StoredEnumForm EnumForm { get; init; }

    /// <summary>A stored token that means null (for example an empty string).</summary>
    public string? Null { get; init; }

    /// <summary>Whether the trailing pad of fixed-width text is not part of the value.</summary>
    public bool Trim { get; init; }

    /// <summary>The <see cref="TimeZoneInfo"/> id of the wall time a column without an offset holds, for a DateTimeOffset.</summary>
    public string? Zone { get; init; }

    /// <summary>A declared token (a bool token, a stored code or a member name) an unrecognized stored value decodes as.</summary>
    public string? Fallback { get; init; }

    /// <summary>A custom <see cref="IDataMappingCodec"/> with a public parameterless constructor. Koan creates one per bound plan.</summary>
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)]
    public Type? Codec { get; init; }

    /// <summary>Whether the custom codec's physical order equals the logical order, so range filters and ordering push down.</summary>
    public bool CodecPreservesOrder { get; init; }
}
