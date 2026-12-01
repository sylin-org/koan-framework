namespace Koan.Data.Cutover.Options;

public sealed class DataCutoverOptions
{
    /// <summary>The operator's assertion that no writer exists outside this host's Data operation horizon.</summary>
    public CutoverWriterOwnership WriterOwnership { get; set; }

    /// <summary>Maximum records held in one raw copy or verification page.</summary>
    public int PageSize { get; set; } = Infrastructure.Constants.DefaultPageSize;

    /// <summary>Maximum physical containers requested from an inspector at once.</summary>
    public int ContainerPageSize { get; set; } = Infrastructure.Constants.DefaultContainerPageSize;

    /// <summary>Maximum containers admitted to one complete source inventory.</summary>
    public int MaximumContainers { get; set; } = Infrastructure.Constants.DefaultMaximumContainers;

    /// <summary>
    /// Source containers the operator accepts leaving behind, such as <c>__EFMigrationsHistory</c> (DATA-0183). A listed
    /// container no Entity root explains no longer blocks the source inventory; it is not copied. Matched against the
    /// container's display path or its address name, case-insensitively.
    /// </summary>
    public List<string> AcknowledgedSourceContainers { get; } = [];

    /// <summary>
    /// Source columns, written <c>table.column</c> in catalog spelling, that no property of a Columns-layout root binds
    /// and that the operator accepts leaving behind (DATA-0183). A listed column no longer blocks promotion; it is not
    /// copied.
    /// </summary>
    public List<string> AcknowledgedUnmappedColumns { get; } = [];
}
