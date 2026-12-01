namespace Koan.Data.Relational.Mapping;

/// <summary>
/// The write half of a row transform (DATA-0183, 03b section M): the column values a row converter adds to every insert
/// and update, outside the compiled map. <see cref="RelationalCommandPlanner"/> appends them and lets the plan guard
/// skip only <see cref="BindingIds"/>.
/// </summary>
internal interface IRelationalRowWriter
{
    /// <summary>The converter's write values for <paramref name="entity"/>, one per declared write column.</summary>
    IReadOnlyList<RelationalValue> Write(object entity);

    /// <summary>The binding ids of those values (<c>Converter:{column}</c>), the only ids the plan guard skips.</summary>
    IReadOnlySet<string> BindingIds { get; }
}
