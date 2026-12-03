using System.Security.Cryptography;

namespace Koan.Storage.Streams;

/// <summary>
/// The content a store writes (ARCH-0151, ruling L1): a read-only stream over the caller's bytes that hashes them as
/// they are read, so the one pass a store makes is also the layer's hash. <see cref="Sha256"/> and <see cref="Length"/>
/// are known only once the content has been read to its end; asked earlier, they throw. The end is a read that
/// returns nothing, or the last of the <see cref="Expected"/> bytes. Disposing it leaves the caller's stream open.
/// </summary>
public sealed class HashedContent : Stream
{
    private readonly Stream _inner;
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private long _read;
    private string? _sha256;

    public HashedContent(Stream inner)
    {
        ArgumentNullException.ThrowIfNull(inner);
        if (!inner.CanRead) throw new ArgumentException("The content must be readable.", nameof(inner));
        _inner = inner;
        Expected = Remaining(inner);
        if (Expected == 0) _sha256 = Convert.ToHexStringLower(_hash.GetHashAndReset());
    }

    /// <summary>How many bytes the content holds, when its stream states it before it is read; null otherwise. A store
    /// that sends a length ahead of the bytes reads it here.</summary>
    public long? Expected { get; }

    /// <summary>Whether the content has been read to its end.</summary>
    public bool Ended => _sha256 is not null;

    /// <summary>The SHA-256 of the bytes read, as lower-case hex; throws until the content is read to its end.</summary>
    public string Sha256 => _sha256 ?? throw NotEnded();

    /// <summary>How many bytes were read; throws until the content is read to its end.</summary>
    public override long Length => Ended ? _read : throw NotEnded();

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;

    public override long Position
    {
        get => _read;
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) => Count(_inner.Read(buffer, offset, count), buffer.AsSpan(offset));

    public override int Read(Span<byte> buffer) => Count(_inner.Read(buffer), buffer);

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        => Count(await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false), buffer.Span);

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    private int Count(int read, ReadOnlySpan<byte> buffer)
    {
        if (Ended) return read == 0 ? 0 : throw new InvalidOperationException("The content was read past its stated end.");

        _hash.AppendData(buffer[..read]);
        _read += read;
        if (read == 0 || _read == Expected) _sha256 = Convert.ToHexStringLower(_hash.GetHashAndReset());
        return read;
    }

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) _hash.Dispose();
        base.Dispose(disposing);
    }

    private static long? Remaining(Stream stream)
    {
        if (!stream.CanSeek) return null;
        try { return stream.Length - stream.Position; }
        catch (NotSupportedException) { return null; }
    }

    private static InvalidOperationException NotEnded()
        => new("The content's hash and length are known once it has been read to its end.");
}
