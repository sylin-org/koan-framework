using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;

namespace Koan.Data.Abstractions.Sources;

/// <summary>A write refused because the Entity is read-only on its route (DATA-0183). Raised before any write.
/// Derives from InvalidOperationException, never NotSupportedException: transition dispatch catches the latter.</summary>
public sealed class StorageReadOnlyException : InvalidOperationException
{
    private const string CascadeVerb = "cascade to";
    private const string SetNullVerb = "set null on";

    /// <summary>Refuses <paramref name="operation"/> because <paramref name="entity"/> itself is read-only on
    /// <paramref name="source"/>.</summary>
    /// <param name="entity">The Entity's short name, as the message names it.</param>
    /// <param name="source">The source the Entity's route resolves to.</param>
    /// <param name="operation">The refused operation.</param>
    /// <param name="reasonCode">The storage policy's read-only reason, one of <see cref="StoragePolicyCodes"/>.</param>
    /// <param name="reason">The reason in words, naming the declaration or the setting that made the Entity read-only.</param>
    /// <param name="correction">The one concrete correction.</param>
    public StorageReadOnlyException(
        string entity,
        string source,
        string operation,
        string reasonCode,
        string reason,
        string correction)
        : base(
            $"{StoragePolicyCodes.ReadOnlyRefused}: {entity} is read-only on source '{source}' ({reason}), " +
            $"so '{operation}' was refused before any write. {correction}")
    {
        Entity = entity;
        SourceName = source;
        Operation = operation;
        ReasonCode = reasonCode;
        Correction = correction;
    }

    /// <summary>Refuses deleting <paramref name="entity"/> because the delete would cascade to, or set null on, records
    /// of <paramref name="cascadeEntity"/>, which is read-only on <paramref name="source"/>. Nothing is deleted.</summary>
    /// <param name="entity">The short name of the Entity whose delete was requested.</param>
    /// <param name="cascadeEntity">The short name of the read-only child Entity the delete would reach.</param>
    /// <param name="onDelete">The child edge's behaviour: <see cref="DeleteBehavior.Cascade"/> or
    /// <see cref="DeleteBehavior.SetNull"/>.</param>
    /// <param name="source">The source the child Entity's route resolves to.</param>
    /// <param name="operation">The refused operation.</param>
    /// <param name="reasonCode">The child's read-only reason, one of <see cref="StoragePolicyCodes"/>.</param>
    /// <param name="reason">The child's reason in words.</param>
    /// <param name="correction">The one concrete correction.</param>
    public StorageReadOnlyException(
        string entity,
        string cascadeEntity,
        DeleteBehavior onDelete,
        string source,
        string operation,
        string reasonCode,
        string reason,
        string correction)
        : base(
            $"{StoragePolicyCodes.ReadOnlyRefused}: deleting {entity} would {CascadeVerbOf(onDelete)} {cascadeEntity} " +
            $"records, and {cascadeEntity} is read-only on source '{source}' ({reason}); nothing was deleted. {correction}")
    {
        Entity = entity;
        CascadeEntity = cascadeEntity;
        SourceName = source;
        Operation = operation;
        ReasonCode = reasonCode;
        Correction = correction;
    }

    /// <summary>The short name of the Entity whose operation was refused.</summary>
    public string Entity { get; }

    /// <summary>The short name of the read-only child Entity a refused delete would cascade to or set null on; null
    /// when <see cref="Entity"/> itself is read-only.</summary>
    public string? CascadeEntity { get; }

    /// <summary>The source of the read-only Entity's route.</summary>
    public string SourceName { get; }

    /// <summary>The refused operation.</summary>
    public string Operation { get; }

    /// <summary>The read-only reason, one of <see cref="StoragePolicyCodes"/>.</summary>
    public string ReasonCode { get; }

    /// <summary>The one concrete correction.</summary>
    public string Correction { get; }

    /// <summary>The stable code, <see cref="StoragePolicyCodes.ReadOnlyRefused"/>.</summary>
    public string Code => StoragePolicyCodes.ReadOnlyRefused;

    private static string CascadeVerbOf(DeleteBehavior onDelete) => onDelete switch
    {
        DeleteBehavior.Cascade => CascadeVerb,
        DeleteBehavior.SetNull => SetNullVerb,
        _ => throw new ArgumentOutOfRangeException(
            nameof(onDelete),
            onDelete,
            "A read-only cascade refusal names a Cascade or SetNull edge.")
    };
}
