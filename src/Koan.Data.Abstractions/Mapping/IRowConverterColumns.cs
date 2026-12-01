namespace Koan.Data.Abstractions;

/// <summary>The bind-time declaration of a row converter: static, so it can never come from configuration (DATA-0183,
/// ruling Q5). Koan copies the lists once when the plan binds and never reads them again.</summary>
public interface IRowConverterColumns
{
    /// <summary>The columns the converter reads, matched against the catalog exactly, then case-insensitively.</summary>
    static abstract IReadOnlyList<string> ReadColumns { get; }

    /// <summary>The columns the converter writes; every write sets each of them, and none may be store-computed.</summary>
    static abstract IReadOnlyList<string> WriteColumns { get; }

    /// <summary>The persisted Entity properties the converter produces; Koan binds no column for them.</summary>
    static abstract IReadOnlyList<string> ClaimedProperties { get; }
}
