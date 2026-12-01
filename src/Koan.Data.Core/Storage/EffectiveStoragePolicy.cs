using System.Reflection;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core.Infrastructure;

namespace Koan.Data.Core;

/// <summary>How one Entity is stored on one source (DATA-0183): its layout and whether it is read-only, with the
/// reason for each. The one resolution every pipeline, adapter and outward surface reads.</summary>
/// <remarks>
/// Layout precedence: framework-entity shield, then <c>Koan:Data:Sources:{s}:Layout</c>, then
/// <c>[Storage(Layout = ...)]</c>, then <see cref="StorageLayout.Document"/>. Read-only precedence:
/// <c>Koan:Data:Sources:{s}:Access=ReadOnly</c> (a ceiling nothing loosens), then the framework-entity shield, then
/// <c>Koan:Data:Sources:{s}:ReadOnly</c>, then <c>[Storage(ReadOnly = true)]</c>, then writable. The relational spine
/// adds one rule of its own: an explicit DATA-0110 map is never the Columns layout.
/// </remarks>
public sealed record EffectiveStoragePolicy
{
    /// <summary>The layout the Entity resolves to on <see cref="Source"/>.</summary>
    public required StorageLayout Layout { get; init; }

    /// <summary>Why <see cref="Layout"/> was chosen: one of the <c>Layout*</c> reasons of <see cref="StoragePolicyCodes"/>.</summary>
    public required string LayoutReason { get; init; }

    /// <summary>Whether Koan refuses every write of the Entity on <see cref="Source"/>.</summary>
    public required bool ReadOnly { get; init; }

    /// <summary>Why <see cref="ReadOnly"/> was chosen: one of the read-only or writable reasons of
    /// <see cref="StoragePolicyCodes"/>.</summary>
    public required string ReadOnlyReason { get; init; }

    /// <summary>The source the policy was resolved for.</summary>
    public required string Source { get; init; }

    /// <summary>True when nothing was declared or configured: Document and writable by default.</summary>
    public bool IsDefault => LayoutReason == StoragePolicyCodes.LayoutDefault && ReadOnlyReason == StoragePolicyCodes.WritableDefault;

    /// <summary>Pure: reads the Entity's own [Storage] (not inherited), [FrameworkEntity], and the source's Access,
    /// Layout and EntityReadOnly. A null source is resolved as the declarations alone.</summary>
    /// <param name="entityType">The Entity type whose own declarations are read.</param>
    /// <param name="source">The source plan of the Entity's route, or null for the declarations alone.</param>
    public static EffectiveStoragePolicy Resolve(Type entityType, DataSourcePlan? source)
    {
        ArgumentNullException.ThrowIfNull(entityType);

        // ADR rule 1 (trap 1): Layout and ReadOnly are never inherited from a base type.
        var own = entityType.GetCustomAttribute<StorageAttribute>(inherit: false);
        var framework = entityType.IsDefined(typeof(FrameworkEntityAttribute), inherit: false);
        var name = source?.Source ?? DataSourcePlan.Default.Source;

        StorageLayout layout;
        string layoutReason;
        if (framework && source?.Layout is not null)
        {
            layout = own?.Layout ?? StorageLayout.Document;
            layoutReason = StoragePolicyCodes.LayoutShielded;
        }
        else if (source?.Layout is { } configured)
        {
            layout = configured;
            layoutReason = configured == StorageLayout.Columns
                ? StoragePolicyCodes.LayoutSourceColumns
                : StoragePolicyCodes.LayoutSourceDocument;
        }
        else if (own?.Layout == StorageLayout.Columns)
        {
            layout = StorageLayout.Columns;
            layoutReason = StoragePolicyCodes.LayoutEntityColumns;
        }
        else
        {
            layout = StorageLayout.Document;
            layoutReason = StoragePolicyCodes.LayoutDefault;
        }

        bool readOnly;
        string readOnlyReason;
        if (source?.Access == DataSourceAccess.ReadOnly)
        {
            readOnly = true;
            readOnlyReason = StoragePolicyCodes.ReadOnlyAccess;
        }
        else if (framework && source?.EntityReadOnly is not null)
        {
            readOnly = own?.ReadOnly ?? false;
            readOnlyReason = StoragePolicyCodes.ReadOnlyShielded;
        }
        else if (source?.EntityReadOnly is { } setting)
        {
            readOnly = setting;
            readOnlyReason = setting ? StoragePolicyCodes.ReadOnlySource : StoragePolicyCodes.WritableSource;
        }
        else if (own?.ReadOnly == true)
        {
            readOnly = true;
            readOnlyReason = StoragePolicyCodes.ReadOnlyEntity;
        }
        else
        {
            readOnly = false;
            readOnlyReason = StoragePolicyCodes.WritableDefault;
        }

        return new EffectiveStoragePolicy
        {
            Layout = layout,
            LayoutReason = layoutReason,
            ReadOnly = readOnly,
            ReadOnlyReason = readOnlyReason,
            Source = name
        };
    }

    /// <summary>The <c>{reason}</c> words of a read-only refusal (DATA-0183, 04 section 4), naming the declaration or
    /// setting that made <paramref name="entity"/> read-only.</summary>
    internal string RefusalReason(string entity) => ReadOnlyReason switch
    {
        StoragePolicyCodes.ReadOnlySource => $"{SourceKey(ConfigurationConstants.Sources.ReadOnly)}=true",
        StoragePolicyCodes.ReadOnlyAccess => $"{SourceKey(ConfigurationConstants.Sources.Access)}={DataSourceAccess.ReadOnly}",
        _ => $"[Storage(ReadOnly = true)] on {entity}"
    };

    /// <summary>The one correction of a read-only refusal (DATA-0183, 04 section 4).</summary>
    internal string RefusalCorrection(string entity) => ReadOnlyReason switch
    {
        StoragePolicyCodes.ReadOnlySource =>
            $"Remove the setting, or set it to false, to write {entity} on this source.",
        StoragePolicyCodes.ReadOnlyAccess =>
            $"Give the source {ConfigurationConstants.Sources.Access}={DataSourceAccess.ReadWrite} with appropriately privileged credentials.",
        _ => $"Set {SourceKey(ConfigurationConstants.Sources.ReadOnly)}=false to write it on this source, or remove ReadOnly from [Storage]."
    };

    /// <summary>The full configuration key <c>Koan:Data:Sources:{Source}:{key}</c>.</summary>
    internal string SourceKey(string key) => $"{ConfigurationConstants.Sources.ForSource(Source)}:{key}";
}
