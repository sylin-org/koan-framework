namespace Koan.Media.Web.Options;

/// <summary>
/// Options bound from <c>Koan:Media:Web</c>. Per MEDIA-0004 §13/§14.
/// </summary>
public sealed class MediaWebOptions
{
    public const string SectionPath = "Koan:Media:Web";

    /// <summary>Hard cap on the longest output edge (pixels). Default 4096.</summary>
    public int MaxOutputEdge { get; set; } = 4096;

    /// <summary>
    /// Hard cap on source megapixels per MEDIA-0004 §13. Default 100MP
    /// (= 10000x10000). Enforced from the source's header before the
    /// decode allocates memory. Set 0 to disable.
    /// </summary>
    public int MaxSourceMegapixels { get; set; } = 100;

    /// <summary>
    /// Hard cap on source animation frame count per MEDIA-0004 §13.
    /// Default 600. Set 0 to disable.
    /// </summary>
    public int MaxFrameCount { get; set; } = 600;

    /// <summary>
    /// Hard cap on the source bytes one render buffers to decode. Default
    /// 256 MiB. Set 0 for the engine's own ceiling of 1 GiB.
    /// </summary>
    public long MaxSourceBytes { get; set; } = 256L * 1024 * 1024;

    /// <summary>
    /// Hard cap on the pixels a render's frames may grow to in total, width times height
    /// times frames. Default 256MP (1 GiB of frames). Set 0 for the engine's own ceiling of 512MP.
    /// </summary>
    public int MaxOutputMegapixels { get; set; } = 256;

    /// <summary>
    /// How many renders may run at once. A request that arrives while every slot is busy is answered
    /// <c>429</c> with <c>Retry-After</c> rather than queued, so a burst of distinct variants cannot buffer
    /// sources and frames without bound. Default: the processor count, never fewer than 2. Set 0 for no limit.
    /// </summary>
    public int MaxConcurrentRenders { get; set; } = Math.Max(2, Environment.ProcessorCount);

    /// <summary>
    /// How many rendered variants one source keeps in the derivation cache. Once a source holds this many,
    /// a further variant is rendered and served but not stored, so distinct query strings cannot grow storage
    /// without bound; stored variants keep serving. Removing the source removes its variants. Default 64.
    /// Set 0 for no cap.
    /// </summary>
    public int MaxDerivationsPerSource { get; set; } = DefaultMaxDerivationsPerSource;

    /// <summary>The cap a source applies when it is built without options.</summary>
    public const int DefaultMaxDerivationsPerSource = 64;

    /// <summary>
    /// When true, unknown query params return 400. When false (default),
    /// they're surfaced via <c>X-Koan-Media-IgnoredParams</c>.
    /// </summary>
    public bool StrictUnknownParams { get; set; } = false;

    /// <summary>
    /// When true (default), allows ad-hoc URLs: query parameters with no recipe
    /// seed, and format shortcuts such as <c>/media/{id}/png</c>. Set false so a URL
    /// can only produce an output the host named in a recipe; the stored original at
    /// <c>/media/{id}</c> is still served.
    /// </summary>
    public bool AllowAdHoc { get; set; } = true;

    /// <summary>
    /// Default cache-control header for variant responses (no
    /// content-addressable hash in the URL). Default
    /// <c>"public, max-age=3600, stale-while-revalidate=86400"</c>.
    /// </summary>
    public string DefaultCacheControl { get; set; } = "public, max-age=3600, stale-while-revalidate=86400";

    /// <summary>
    /// The one storage container <c>/media/ref/{key}</c> serves from (SEC-0043 §7). Unset (default), it is the default
    /// storage profile's container, where <c>MediaRef.Upload</c> stores. A request that names any other container through
    /// <c>?container=</c> is answered 404; the route never addresses a container the caller chooses.
    /// </summary>
    public string? RefContainer { get; set; }

}
