using Koan.Media.Abstractions.Recipes;
using Koan.Media.Core.Pipeline;
using Koan.Media.Web.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Koan.Media.Web.Routing;

/// <summary>
/// Default <see cref="IOverlayResolver"/> backed by the app's
/// registered <see cref="IMediaSource"/> + <see cref="IMediaRecipeRegistry"/>.
///
/// <para>Overlay ids share the same id space as the host media — so a
/// brand logo uploaded as a regular MediaEntity can be referenced as an
/// overlay without separate registration. When the layer pins a recipe
/// (<see cref="MediaOverlaySource.RecipeName"/>), this resolver runs the
/// overlay's bytes through that recipe before returning, honoring the
/// MEDIA-0004 §7 depth-2 recursion cap.</para>
/// </summary>
public sealed class DefaultOverlayResolver : IOverlayResolver
{
    private readonly IMediaSource _source;
    private readonly IMediaRecipeRegistry _registry;
    private readonly ILogger<DefaultOverlayResolver> _logger;
    private readonly IOptions<MediaWebOptions>? _options;

    public DefaultOverlayResolver(
        IMediaSource source,
        IMediaRecipeRegistry registry,
        ILogger<DefaultOverlayResolver> logger,
        IOptions<MediaWebOptions>? options = null)
    {
        _source = source;
        _registry = registry;
        _logger = logger;
        _options = options;
    }

    public async Task<Stream?> Open(MediaOverlaySource source, int depth, CancellationToken ct)
    {
        if (depth > OverlayCompositor.MaxRecipeDepth)
        {
            _logger.LogWarning(
                "Overlay recipe nesting exceeded depth cap ({Cap}); rejecting recursive overlay '{Id}'.",
                OverlayCompositor.MaxRecipeDepth, source.MediaId);
            return null;
        }

        // SEC-0043: a composition is cached and served under its base row, so media whose Entity declares a read
        // restriction is never an overlay input. Composed onto an open base it would reach callers its declaration forbids.
        var head = await _source.Head(source.MediaId, ct).ConfigureAwait(false);
        if (head is null) return null;
        if (head.Private)
        {
            _logger.LogWarning(
                "Overlay '{Id}' is media with a declared read restriction; it cannot be composed onto other media.",
                source.MediaId);
            return null;
        }

        var handle = await _source.Open(source.MediaId, ct).ConfigureAwait(false);
        if (handle is null) return null;

        // No recipe → hand back the raw source bytes; compositor decodes.
        if (string.IsNullOrEmpty(source.RecipeName))
        {
            return handle.Bytes;
        }

        var recipe = _registry.Find(source.RecipeName);
        if (recipe is null)
        {
            _logger.LogWarning(
                "Overlay '{Id}' requested recipe '{Recipe}' but no such recipe is registered; returning raw bytes.",
                source.MediaId, source.RecipeName);
            return handle.Bytes;
        }

        // Apply the recipe and return the processed bytes as a fresh
        // MemoryStream so the compositor's Image.LoadAsync sees a regular
        // stream. The handle's source stream is disposed inside AsMedia().
        // Per MEDIA-0008 the recipe writes directly into the MemoryStream
        // we hand back to the compositor — no intermediate byte[].
        try
        {
            var buffer = new MemoryStream();
            // The overlay's own render obeys the host's limits, as the request's render does.
            var limits = _options?.Value;
            await handle.Bytes.AsMedia(_logger, limits: limits is null ? null : new MediaPipelineLimits
                {
                    MaxSourceMegapixels = limits.MaxSourceMegapixels,
                    MaxFrameCount = limits.MaxFrameCount,
                    MaxSourceBytes = limits.MaxSourceBytes,
                    MaxOutputMegapixels = limits.MaxOutputMegapixels,
                    MaxOutputEdge = limits.MaxOutputEdge,
                })
                .Apply(recipe)
                .WriteTo(buffer, ct).ConfigureAwait(false);
            buffer.Position = 0;
            return buffer;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Overlay '{Id}' recipe '{Recipe}' application failed; layer will be skipped.",
                source.MediaId, source.RecipeName);
            return null;
        }
    }
}
