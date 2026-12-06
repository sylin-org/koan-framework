namespace Koan.Data.Abstractions.Annotations;

/// <summary>Declares the row converter of an Entity bound with the Columns layout (DATA-0183). Apply the closed
/// generic <see cref="RowConverterAttribute{TConverter}"/>; this base lets the binder read the converter's static
/// declaration without constructing a generic type at run time.</summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public abstract class RowConverterAttribute : Attribute, IEntityDeclaration
{
    private protected RowConverterAttribute()
    {
    }

    /// <summary>The converter type.</summary>
    public abstract Type ConverterType { get; }

    /// <summary>The columns the converter reads.</summary>
    public abstract IReadOnlyList<string> ReadColumns { get; }

    /// <summary>The columns the converter writes.</summary>
    public abstract IReadOnlyList<string> WriteColumns { get; }

    /// <summary>The Entity properties the converter produces.</summary>
    public abstract IReadOnlyList<string> ClaimedProperties { get; }

    /// <summary>Creates one converter instance; the binder casts it to <see cref="EntityRowConverter{TEntity}"/>.</summary>
    public abstract object CreateConverter();
}
