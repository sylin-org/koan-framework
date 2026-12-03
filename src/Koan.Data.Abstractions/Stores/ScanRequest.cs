namespace Koan.Data.Abstractions.Stores;

/// <summary>
/// What a <see cref="IDataStore{TEntity,TKey}.Scan"/> is for. It carries no filter and no order: the framework applies
/// both over what the scan yields.
/// </summary>
/// <param name="BatchSize">How many records the framework expects to take at a time, as a hint for paging; null when it
/// will take everything.</param>
/// <param name="KeysOnly">The framework reads only each record's identity and managed values, so a store may leave the
/// rest of the Entity unread.</param>
public readonly record struct ScanRequest(int? BatchSize = null, bool KeysOnly = false);
