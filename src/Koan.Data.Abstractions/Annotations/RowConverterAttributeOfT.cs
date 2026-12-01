namespace Koan.Data.Abstractions.Annotations;

/// <summary>Declares <typeparamref name="TConverter"/> as the row converter of the Entity it decorates (DATA-0183).
/// The converter derives from <see cref="EntityRowConverter{TEntity}"/> of that Entity and implements
/// <see cref="IRowConverterColumns"/>.</summary>
/// <typeparam name="TConverter">The converter type.</typeparam>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class RowConverterAttribute<TConverter> : RowConverterAttribute
    where TConverter : class, IRowConverterColumns, new()
{
    /// <inheritdoc />
    public override Type ConverterType => typeof(TConverter);

    /// <inheritdoc />
    public override IReadOnlyList<string> ReadColumns => TConverter.ReadColumns;

    /// <inheritdoc />
    public override IReadOnlyList<string> WriteColumns => TConverter.WriteColumns;

    /// <inheritdoc />
    public override IReadOnlyList<string> ClaimedProperties => TConverter.ClaimedProperties;

    /// <inheritdoc />
    public override object CreateConverter() => new TConverter();
}
