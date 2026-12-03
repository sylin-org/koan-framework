namespace Koan.Data.Abstractions.Naming;

/// <summary>
/// A container's physical name (a table, a collection, a key prefix), issued by the framework under the store's name
/// grammar. Only the framework constructs one, so a store never composes, truncates or hashes a container name itself.
/// </summary>
public sealed record ContainerName
{
    internal ContainerName(string value) => Value = value;

    /// <summary>The name, as the store spells it.</summary>
    public string Value { get; }

    public override string ToString() => Value;
}

/// <summary>An index's physical name, issued by the framework under the store's name grammar.</summary>
public sealed record IndexName
{
    internal IndexName(string value) => Value = value;

    /// <summary>The name, as the store spells it.</summary>
    public string Value { get; }

    public override string ToString() => Value;
}

/// <summary>A member's stored field name, issued by the framework once per binding.</summary>
public sealed record FieldName
{
    internal FieldName(string value) => Value = value;

    /// <summary>The name, as the store spells it.</summary>
    public string Value { get; }

    public override string ToString() => Value;
}
