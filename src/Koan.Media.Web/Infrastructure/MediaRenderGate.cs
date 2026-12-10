using Koan.Media.Web.Options;
using Microsoft.Extensions.Options;

namespace Koan.Media.Web.Infrastructure;

/// <summary>
/// The one chokepoint on how many renders run at once (<see cref="MediaWebOptions.MaxConcurrentRenders"/>). A render
/// buffers its source and decoded frames, so the pipeline's per-render limits bound one request but not a burst of them;
/// this bounds the burst. Entry never waits: a caller that finds every slot busy is refused, not queued.
/// </summary>
public sealed class MediaRenderGate
{
    private readonly SemaphoreSlim? _slots;

    public MediaRenderGate(IOptions<MediaWebOptions> options)
    {
        var max = options.Value.MaxConcurrentRenders;
        _slots = max > 0 ? new SemaphoreSlim(max, max) : null;
    }

    /// <summary>Takes a render slot when one is free. Dispose the lease to give the slot back.</summary>
    public bool TryEnter(out Lease lease)
    {
        if (_slots is null)
        {
            lease = default;
            return true;
        }

        if (!_slots.Wait(0))
        {
            lease = default;
            return false;
        }

        lease = new Lease(_slots);
        return true;
    }

    /// <summary>A held render slot.</summary>
    public readonly struct Lease : IDisposable
    {
        private readonly SemaphoreSlim? _slots;

        internal Lease(SemaphoreSlim slots) => _slots = slots;

        public void Dispose() => _slots?.Release();
    }
}
