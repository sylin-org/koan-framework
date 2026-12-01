using System.Reflection;
using Koan.Core.Diagnostics;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Core.Infrastructure;

namespace Koan.Data.Core;

/// <summary>
/// Records the storage policy's non-default decisions as runtime facts (DATA-0183, 04 section 10): the layout and
/// read-only elections, the framework-entity shield, and a Columns layout on an adapter that does not honour it.
/// Nothing is recorded for the default policy or for <see cref="StoragePolicyCodes.ReadOnlyAccess"/> (the source's
/// decision, not the Entity's), so the greenfield fact set is unchanged.
/// </summary>
internal static class StorageFacts
{
    private const string FactSource = "Koan.Data.Core";
    private const string SubjectPrefix = "storage:";

    /// <summary>Records the layout and read-only facts of <paramref name="policy"/> when it is not the default.</summary>
    internal static void RecordPolicy(
        IServiceProvider services,
        Type entityType,
        EffectiveStoragePolicy policy,
        bool columnsLayoutSupported)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentNullException.ThrowIfNull(policy);
        if (policy.IsDefault) return;
        if (services.GetService(typeof(IKoanRuntimeFactRecorder)) is not IKoanRuntimeFactRecorder recorder) return;

        var entity = entityType.Name;
        var own = entityType.GetCustomAttribute<StorageAttribute>(inherit: false);
        var layoutKey = policy.SourceKey(ConfigurationConstants.Sources.Layout);
        var readOnlyKey = policy.SourceKey(ConfigurationConstants.Sources.ReadOnly);

        (KoanFactState State, string Summary)? layout = policy.LayoutReason switch
        {
            StoragePolicyCodes.LayoutEntityColumns => (KoanFactState.Selected,
                $"{entity} binds columns at source '{policy.Source}' ([Storage(Layout = {StorageLayout.Columns})])."),
            StoragePolicyCodes.LayoutSourceColumns => (KoanFactState.Selected,
                $"{entity} binds columns at source '{policy.Source}' ({layoutKey}={StorageLayout.Columns})."),
            StoragePolicyCodes.LayoutSourceDocument => (KoanFactState.Selected,
                $"{entity} is stored as a document at source '{policy.Source}' ({layoutKey}={StorageLayout.Document})."),
            StoragePolicyCodes.LayoutShielded => (KoanFactState.Defaulted,
                $"{entity} is framework infrastructure; {layoutKey} does not apply to it."),
            _ => null
        };
        if (columnsLayoutSupported && layout is { } elected)
            Record(recorder, StoragePolicyCodes.LayoutFact, elected.State, entityType, policy, elected.Summary, policy.LayoutReason);

        (KoanFactState State, string Summary)? readOnly = policy.ReadOnlyReason switch
        {
            StoragePolicyCodes.ReadOnlyEntity => (KoanFactState.Selected,
                $"{entity} is read-only at source '{policy.Source}' ([Storage(ReadOnly = true)])."),
            StoragePolicyCodes.ReadOnlySource => (KoanFactState.Selected,
                $"{entity} is read-only at source '{policy.Source}' ({readOnlyKey}=true)."),
            StoragePolicyCodes.WritableSource => (KoanFactState.Selected,
                own?.ReadOnly == true
                    ? $"{entity} is writable at source '{policy.Source}': {readOnlyKey}=false overrides [Storage(ReadOnly = true)]."
                    : $"{entity} is writable at source '{policy.Source}' ({readOnlyKey}=false)."),
            StoragePolicyCodes.ReadOnlyShielded => (KoanFactState.Defaulted,
                $"{entity} is framework infrastructure; {readOnlyKey} does not apply to it."),
            _ => null
        };
        if (readOnly is { } decided)
            Record(recorder, StoragePolicyCodes.ReadOnlyFact, decided.State, entityType, policy, decided.Summary, policy.ReadOnlyReason);
    }

    /// <summary>Records that <paramref name="entityType"/> resolved the Columns layout on an adapter that does not
    /// declare <c>DataCaps.Schema.ColumnsLayout</c>, so the adapter stores it as a document.</summary>
    internal static void RecordLayoutNotApplicable(
        IServiceProvider services,
        Type entityType,
        EffectiveStoragePolicy policy,
        string provider)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentNullException.ThrowIfNull(policy);
        if (services.GetService(typeof(IKoanRuntimeFactRecorder)) is not IKoanRuntimeFactRecorder recorder) return;
        Record(
            recorder,
            StoragePolicyCodes.LayoutFact,
            KoanFactState.Defaulted,
            entityType,
            policy,
            LayoutNotApplicableSummary(entityType, provider),
            StoragePolicyCodes.LayoutNotApplicable);
    }

    /// <summary>The words of the layout-not-applicable fact, also logged once when the repository is created.</summary>
    internal static string LayoutNotApplicableSummary(Type entityType, string provider)
        => $"{entityType.Name} declares the {StorageLayout.Columns} layout; the {provider} adapter stores it as a document.";

    /// <summary>Records that <paramref name="entityType"/> declares row converter <paramref name="converterType"/> although
    /// its layout is not Columns, or its adapter does not declare <c>DataCaps.Schema.ColumnsLayout</c>, so the converter is
    /// inert (DATA-0183, T3b).</summary>
    internal static void RecordConverterNotApplicable(
        IServiceProvider services,
        Type entityType,
        EffectiveStoragePolicy policy,
        Type converterType)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(converterType);
        if (services.GetService(typeof(IKoanRuntimeFactRecorder)) is not IKoanRuntimeFactRecorder recorder) return;
        Record(
            recorder,
            StoragePolicyCodes.ConverterFact,
            KoanFactState.Defaulted,
            entityType,
            policy,
            ConverterNotApplicableSummary(entityType, converterType),
            StoragePolicyCodes.ConverterNotApplicable);
    }

    /// <summary>The words of the converter-not-applicable fact.</summary>
    internal static string ConverterNotApplicableSummary(Type entityType, Type converterType)
        => $"{entityType.Name} declares row converter {converterType.Name}; it applies only to the {StorageLayout.Columns} layout.";

    private static void Record(
        IKoanRuntimeFactRecorder recorder,
        string code,
        KoanFactState state,
        Type entityType,
        EffectiveStoragePolicy policy,
        string summary,
        string reason)
    {
        var fullName = entityType.FullName ?? entityType.Name;
        recorder.Record(new KoanFactDescriptor(
            code,
            KoanFactKind.Election,
            state,
            $"{SubjectPrefix}{fullName}@{policy.Source}",
            summary,
            reason,
            null,
            FactSource,
            fullName));
    }
}
