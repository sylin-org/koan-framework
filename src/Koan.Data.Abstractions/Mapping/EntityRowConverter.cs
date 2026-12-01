namespace Koan.Data.Abstractions;

/// <summary>Translates between an Entity and the raw row for the properties it claims (DATA-0183). Declared with
/// <c>[RowConverter&lt;TConverter&gt;]</c> and honoured by the Columns layout. Koan creates one instance per bound plan;
/// it must be stateless and thread-safe.</summary>
/// <typeparam name="TEntity">The Entity the converter fills and reads.</typeparam>
public abstract class EntityRowConverter<TEntity> where TEntity : class
{
    /// <summary>Fills claimed properties. The row holds exactly the declared read columns, in catalog spelling, as raw
    /// driver values, with null for NULL.</summary>
    /// <param name="row">The declared read columns of one row.</param>
    /// <param name="entity">The Entity being hydrated; its unclaimed properties are already set.</param>
    public abstract void Read(IReadOnlyDictionary<string, object?> row, TEntity entity);

    /// <summary>Sets every declared write column from the Entity. Values reach the driver untouched by any codec.</summary>
    /// <param name="entity">The Entity being written.</param>
    /// <param name="row">The row to fill: every declared write column must be set, and no other.</param>
    public abstract void Write(TEntity entity, IDictionary<string, object?> row);
}
