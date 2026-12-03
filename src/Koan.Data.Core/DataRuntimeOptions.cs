namespace Koan.Data.Core;

public sealed class DataRuntimeOptions
{
    /// <summary>Maximum memoized healthy targets per source-readiness stage and host.</summary>
    public int ReadinessCacheEntries { get; set; } = 4096;

    /// <summary>Maximum observations retained in each host-owned Data diagnostics category.</summary>
    public int DiagnosticEntries { get; set; } = Infrastructure.Constants.Defaults.DiagnosticSourceEntries;

    /// <summary>Maximum restricted native evidence records retained by one host.</summary>
    public int NativeEvidenceEntries { get; set; } = Infrastructure.Constants.Defaults.NativeEvidenceEntries;

    /// <summary>Maximum storage anchors and physical names retained per category and host.</summary>
    public int StorageNameCacheEntries { get; set; } = Infrastructure.Constants.Defaults.StorageNameCacheEntries;

    /// <summary>Maximum named source declarations admitted while one host is composed.</summary>
    public int SourceEntries { get; set; } = Infrastructure.Constants.Defaults.SourceEntries;

    /// <summary>Maximum immutable named-source plans memoized by one host; beyond it the least recently used is minted again on its next use.</summary>
    public int SourcePlanEntries { get; set; } = Infrastructure.Constants.Defaults.SourcePlanEntries;

    /// <summary>Maximum source bindings (an Entity on one route generation, with its repository) memoized by one host; beyond it the least recently used is created again on its next use.</summary>
    public int RepositoryEntries { get; set; } = Infrastructure.Constants.Defaults.RepositoryEntries;

    /// <summary>Maximum storage variants (a partition and container-name axis, with the name issued for them) one source binding holds besides its default; beyond it the least recently used is issued again on its next use.</summary>
    public int StorageVariantEntries { get; set; } = Infrastructure.Constants.Defaults.StorageVariantEntries;

    /// <summary>Maximum polymorphic Entity views memoized by one host; beyond it the least recently used is created again on its next use.</summary>
    public int VariantRepositoryEntries { get; set; } = Infrastructure.Constants.Defaults.VariantRepositoryEntries;

    /// <summary>
    /// How often the <c>data:lexical</c> readiness contributor measures whether each declared lexical index is current.
    /// A measurement counts the entity's container, so a probe runs it at most once per interval per entity and
    /// answers the last measurement in between; <c>Entity.SearchIndex.Status()</c> is always exact.
    /// </summary>
    public TimeSpan LexicalReadinessInterval { get; set; } = TimeSpan.FromMinutes(5);
}
