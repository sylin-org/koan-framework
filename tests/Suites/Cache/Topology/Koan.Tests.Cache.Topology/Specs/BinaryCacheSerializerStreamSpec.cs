using Koan.Cache.Abstractions.Primitives;
using Koan.Cache.Serialization;

namespace Koan.Tests.Cache.Topology.Specs;

public sealed class BinaryCacheSerializerStreamSpec
{
    private const int PayloadLength = 4096;
    private const int ChunkLength = 7;

    [Fact]
    public async Task Stream_that_completes_asynchronously_is_serialized_whole()
    {
        var expected = new byte[PayloadLength];
        for (var i = 0; i < expected.Length; i++)
        {
            expected[i] = (byte)(i % 251);
        }

        await using var source = new YieldingStream(expected, ChunkLength);
        var serializer = new BinaryCacheSerializer();

        var cached = await serializer.Serialize(
            source,
            typeof(Stream),
            new CacheEntryOptions(),
            TestContext.Current.CancellationToken);

        cached.ToBytes().ToArray().Should().Equal(expected);
        source.AsyncReads.Should().BeGreaterThan(1);
    }

    [Fact]
    public async Task Stream_is_serialized_from_its_current_position()
    {
        var payload = new byte[] { 1, 2, 3, 4, 5, 6 };
        await using var source = new YieldingStream(payload, ChunkLength);
        source.Position = 2;
        var serializer = new BinaryCacheSerializer();

        var cached = await serializer.SerializeAsync<Stream>(
            source,
            new CacheEntryOptions(),
            TestContext.Current.CancellationToken);

        cached.ToBytes().ToArray().Should().Equal(3, 4, 5, 6);
    }

    // Read-only stream whose async reads always yield before returning a small chunk, so any caller
    // that does not await the copy observes an incomplete buffer.
    private sealed class YieldingStream(byte[] payload, int chunkLength) : Stream
    {
        private int _position;

        public int AsyncReads { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => false;

        public override long Length => payload.Length;

        public override long Position
        {
            get => _position;
            set => _position = checked((int)value);
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            AsyncReads++;
            return ReadChunk(buffer.Span);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count)
            => throw new NotSupportedException("YieldingStream only reads asynchronously.");

        public override long Seek(long offset, SeekOrigin origin)
            => throw new NotSupportedException();

        public override void SetLength(long value)
            => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
            => throw new NotSupportedException();

        public override void Flush()
        {
        }

        private int ReadChunk(Span<byte> destination)
        {
            var count = Math.Min(Math.Min(chunkLength, destination.Length), payload.Length - _position);
            if (count <= 0)
            {
                return 0;
            }

            payload.AsSpan(_position, count).CopyTo(destination);
            _position += count;
            return count;
        }
    }
}
