using System.Security.Cryptography;
using AwesomeAssertions;
using Koan.Storage.Streams;

namespace Koan.Storage.Core.Tests.Specs;

/// <summary>The stream work stores share (storage tool T1).</summary>
public sealed class BlobStreamsSpec
{
    [Theory]
    [InlineData(10, 64)]
    [InlineData(200_000, 64 * 1024)]
    public async Task Buffer_reads_an_unknown_length_input_once_into_a_seekable_hashed_copy(int size, int memoryBound)
    {
        var payload = RandomNumberGenerator.GetBytes(size);

        var buffered = await BlobStreams.Buffer(new OneWay(payload), memoryBound: memoryBound);
        await using (buffered.Content)
        {
            buffered.Length.Should().Be(size);
            buffered.Sha256.Should().Be(Convert.ToHexStringLower(SHA256.HashData(payload)));
            buffered.Content.CanSeek.Should().BeTrue();
            buffered.Content.Position.Should().Be(0);
            (await ReadAll(buffered.Content)).Should().Equal(payload);
        }
    }

    [Fact]
    public async Task Buffer_past_its_memory_bound_moves_to_a_file_that_is_gone_once_the_copy_is_disposed()
    {
        var buffered = await BlobStreams.Buffer(new OneWay(new byte[4096]), memoryBound: 1024);

        var file = buffered.Content.Should().BeOfType<FileStream>().Subject;
        var path = file.Name;
        File.Exists(path).Should().BeTrue();
        await buffered.Content.DisposeAsync();
        File.Exists(path).Should().BeFalse();
    }

    [Fact]
    public async Task FromCallback_yields_what_the_callback_is_given()
    {
        var payload = RandomNumberGenerator.GetBytes(300_000);

        await using var stream = await BlobStreams.FromCallback(
            (callback, ct) => callback(new MemoryStream(payload), ct));

        (await ReadAll(stream)).Should().Equal(payload);
    }

    [Fact]
    public async Task FromCallback_throws_a_failure_before_the_first_byte_natively_and_at_once()
    {
        var act = () => BlobStreams.FromCallback((_, _) => throw new FileNotFoundException("absent"));

        await act.Should().ThrowAsync<FileNotFoundException>();
    }

    [Fact]
    public async Task FromCallback_throws_a_failure_after_the_first_byte_from_the_read_that_meets_it()
    {
        await using var stream = await BlobStreams.FromCallback(async (callback, ct) =>
        {
            await callback(new MemoryStream([1, 2, 3]), ct);
            throw new IOException("dropped");
        });

        var act = () => ReadAll(stream);

        await act.Should().ThrowAsync<IOException>().WithMessage("dropped");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Slice_returns_the_bytes_from_the_start_for_the_count(bool seekable)
    {
        var payload = "0123456789"u8.ToArray();
        Stream source = seekable ? new MemoryStream(payload) : new OneWay(payload);

        await using var slice = await BlobStreams.Slice(source, 3, 4);

        (await ReadAll(slice)).Should().Equal("3456"u8.ToArray());
    }

    [Fact]
    public async Task Slice_without_a_count_reads_to_the_end()
    {
        await using var slice = await BlobStreams.Slice(new OneWay("0123456789"u8.ToArray()), 7, null);

        (await ReadAll(slice)).Should().Equal("789"u8.ToArray());
    }

    private static async Task<byte[]> ReadAll(Stream stream)
    {
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy);
        return copy.ToArray();
    }

    /// <summary>A stream that can only be read forward, of a length it does not report.</summary>
    private sealed class OneWay(byte[] bytes) : Stream
    {
        private readonly MemoryStream _inner = new(bytes);
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
