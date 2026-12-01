namespace Koan.Data.Relational.Orchestration;

/// <summary>
/// The neutral family of a column's native type, as a store's catalog describes it (DATA-0183).
///
/// <para>A store reads its own type spelling into one family when it binds a table Koan did not create, so the
/// framework can choose a value codec and the comparisons the stored form honours. It is report-grade:
/// <see cref="IRelationalDdlExecutor.ColumnMatches"/> never sees it, and <see cref="Unknown"/> is the honest answer for
/// a column whose type the store cannot name.</para>
/// </summary>
public enum RelationalColumnFamily
{
    /// <summary>The store cannot name the type, or declares none.</summary>
    Unknown = 0,

    /// <summary>Character data.</summary>
    Text = 1,

    /// <summary>An integral number.</summary>
    Integer = 2,

    /// <summary>A binary floating-point number.</summary>
    Real = 3,

    /// <summary>An exact decimal number.</summary>
    Decimal = 4,

    /// <summary>A native boolean.</summary>
    Boolean = 5,

    /// <summary>Binary data.</summary>
    Binary = 6,

    /// <summary>A native UUID.</summary>
    Uuid = 7,

    /// <summary>A calendar date without a time of day.</summary>
    Date = 8,

    /// <summary>A time of day without a date.</summary>
    Time = 9,

    /// <summary>A date and time without an offset or zone.</summary>
    Timestamp = 10,

    /// <summary>A date and time with an offset or zone.</summary>
    TimestampTz = 11,

    /// <summary>A duration.</summary>
    Interval = 12,

    /// <summary>Native JSON.</summary>
    Json = 13
}
