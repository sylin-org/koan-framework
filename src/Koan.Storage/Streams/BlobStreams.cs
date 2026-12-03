using System.Buffers;
using System.IO.Pipelines;
using System.Security.Cryptography;
using Koan.Core.Routes;

namespace Koan.Storage.Streams;

/// <summary>
/// The stream work every store would otherwise write for itself (ARCH-0151, storage tool T1): a bounded buffer for an
/// input whose length is not known, a bridge from an SDK that hands its bytes to a callback, and a range slice over a
/// plain stream. A store supplies its native stream or callback; nothing here knows a store.
/// </summary>
public static class BlobStreams
{
    /// <summary>How much of an unknown-length input <see cref="Buffer"/> keeps in memory before it moves to a file.</summary>
    public const int MemoryBound = 4 * 1024 * 1024;

    private const int Chunk = 81920;

    // Spilled buffers live under the application's own local route and are deleted when their stream closes.
    private static readonly Lazy<LocalRoute> Spill = new(static () => LocalRoute.Of(null, "storage-temp"));

    /// <summary>
    /// Reads <paramref name="input"/> to its end once, hashing it as it goes, into a seekable copy: memory up to
    /// <paramref name="memoryBound"/> bytes, then a temporary file under <c>.koan/storage-temp</c> that is deleted
    /// when the copy is disposed. The copy is positioned at its start.
    /// </summary>
    public static async Task<BufferedBlob> Buffer(Stream input, CancellationToken ct = default, int memoryBound = MemoryBound)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentOutOfRangeException.ThrowIfNegative(memoryBound);

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Stream target = new MemoryStream();
        var spilled = false;
        long length = 0;
        var chunk = ArrayPool<byte>.Shared.Rent(Chunk);
        try
        {
            int read;
            while ((read = await input.ReadAsync(chunk.AsMemory(0, Chunk), ct).ConfigureAwait(false)) > 0)
            {
                hash.AppendData(chunk, 0, read);
                if (!spilled && length + read > memoryBound)
                {
                    var file = OpenSpill();
                    target.Position = 0;
                    await target.CopyToAsync(file, ct).ConfigureAwait(false);
                    await target.DisposeAsync().ConfigureAwait(false);
                    target = file;
                    spilled = true;
                }

                await target.WriteAsync(chunk.AsMemory(0, read), ct).ConfigureAwait(false);
                length += read;
            }

            target.Position = 0;
            return new BufferedBlob(target, Convert.ToHexStringLower(hash.GetHashAndReset()), length);
        }
        catch
        {
            await target.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
        }
    }

    /// <summary>
    /// A stream over bytes an SDK hands to a callback. <paramref name="produce"/> runs the SDK call with the callback
    /// it should receive; the returned stream yields what the callback is given, with bounded memory. The call is
    /// awaited until the callback first runs or the call ends, so a failure before any byte (a missing object) is
    /// thrown here, natively; a later one is thrown by the read that meets it. Disposing the stream stops the call.
    /// </summary>
    public static async Task<Stream> FromCallback(
        Func<Func<Stream, CancellationToken, Task>, CancellationToken, Task> produce,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(produce);

        var pipe = new Pipe(new PipeOptions(
            pauseWriterThreshold: 256 * 1024,
            resumeWriterThreshold: 128 * 1024,
            useSynchronizationContext: false));
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var producerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        async Task Consume(Stream source, CancellationToken token)
        {
            ready.TrySetResult();
            while (true)
            {
                var memory = pipe.Writer.GetMemory(64 * 1024);
                var read = await source.ReadAsync(memory, token).ConfigureAwait(false);
                if (read == 0) break;
                pipe.Writer.Advance(read);
                var flush = await pipe.Writer.FlushAsync(token).ConfigureAwait(false);
                if (flush.IsCanceled || flush.IsCompleted) break;
            }
        }

        var producer = Pump(produce, Consume, pipe.Writer, ready, producerCts.Token);
        try
        {
            await ready.Task.ConfigureAwait(false);
        }
        catch
        {
            try { producerCts.Cancel(); } catch (ObjectDisposedException) { }
            await pipe.Reader.CompleteAsync().ConfigureAwait(false);
            try { await producer.ConfigureAwait(false); } catch { /* the failure already thrown is the one that counts */ }
            producerCts.Dispose();
            throw;
        }

        return new CallbackStream(pipe.Reader, producer, producerCts);
    }

    /// <summary>
    /// Bytes <paramref name="from"/> onward of <paramref name="source"/>, at most <paramref name="count"/> of them
    /// (all the rest when null), without buffering: a seekable source is positioned, any other is read past. The
    /// slice owns <paramref name="source"/>.
    /// </summary>
    public static async Task<Stream> Slice(Stream source, long from, long? count, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegative(from);
        if (count is < 0) throw new ArgumentOutOfRangeException(nameof(count));

        try
        {
            if (source.CanSeek)
            {
                source.Seek(from, SeekOrigin.Current);
            }
            else if (from > 0)
            {
                var chunk = ArrayPool<byte>.Shared.Rent(Chunk);
                try
                {
                    var remaining = from;
                    while (remaining > 0)
                    {
                        var read = await source.ReadAsync(chunk.AsMemory(0, (int)Math.Min(Chunk, remaining)), ct).ConfigureAwait(false);
                        if (read == 0) break;
                        remaining -= read;
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(chunk);
                }
            }
        }
        catch
        {
            await source.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return count is null ? source : new LimitedStream(source, count.Value);
    }

    private static FileStream OpenSpill()
    {
        var directory = Spill.Value.EnsureDirectory();
        var path = Path.Combine(directory, Guid.CreateVersion7().ToString("N") + ".part");
        return new FileStream(
            path,
            FileMode.CreateNew,
            FileAccess.ReadWrite,
            FileShare.None,
            Chunk,
            FileOptions.Asynchronous | FileOptions.DeleteOnClose | FileOptions.SequentialScan);
    }

    private static async Task Pump(
        Func<Func<Stream, CancellationToken, Task>, CancellationToken, Task> produce,
        Func<Stream, CancellationToken, Task> consume,
        PipeWriter writer,
        TaskCompletionSource ready,
        CancellationToken ct)
    {
        try
        {
            await produce(consume, ct).ConfigureAwait(false);
            await writer.CompleteAsync().ConfigureAwait(false);
            ready.TrySetResult();
        }
        catch (OperationCanceledException canceled) when (ct.IsCancellationRequested)
        {
            await writer.CompleteAsync(canceled).ConfigureAwait(false);
            ready.TrySetCanceled(canceled.CancellationToken);
        }
        catch (Exception failure)
        {
            await writer.CompleteAsync(failure).ConfigureAwait(false);
            ready.TrySetException(failure);
        }
    }

    private sealed class CallbackStream(PipeReader reader, Task producer, CancellationTokenSource producerCts) : ReadOnlyStream
    {
        private readonly Stream _inner = reader.AsStream(leaveOpen: false);
        private int _disposed;

        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => _inner.ReadAsync(buffer, cancellationToken);

        protected override void Dispose(bool disposing)
        {
            if (disposing && Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                try { producerCts.Cancel(); } catch (ObjectDisposedException) { }
                _inner.Dispose();
                try { producer.GetAwaiter().GetResult(); } catch { /* stopped on purpose */ }
                producerCts.Dispose();
            }

            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                try { producerCts.Cancel(); } catch (ObjectDisposedException) { }
                await _inner.DisposeAsync().ConfigureAwait(false);
                try { await producer.ConfigureAwait(false); } catch { /* stopped on purpose */ }
                producerCts.Dispose();
            }

            await base.DisposeAsync().ConfigureAwait(false);
        }
    }

    private sealed class LimitedStream(Stream inner, long count) : ReadOnlyStream
    {
        private long _remaining = count;

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_remaining <= 0) return 0;
            var read = inner.Read(buffer, offset, (int)Math.Min(count, _remaining));
            _remaining -= read;
            return read;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_remaining <= 0) return 0;
            var read = await inner.ReadAsync(buffer[..(int)Math.Min(buffer.Length, _remaining)], cancellationToken).ConfigureAwait(false);
            _remaining -= read;
            return read;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            await inner.DisposeAsync().ConfigureAwait(false);
            await base.DisposeAsync().ConfigureAwait(false);
        }
    }

    private abstract class ReadOnlyStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

/// <summary>An input read once into a seekable copy: the copy (dispose it), its SHA-256 as lowercase hex, and its length.</summary>
public readonly record struct BufferedBlob(Stream Content, string Sha256, long Length);
