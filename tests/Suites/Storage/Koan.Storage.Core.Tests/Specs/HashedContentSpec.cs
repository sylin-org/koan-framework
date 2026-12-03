using System.Security.Cryptography;
using AwesomeAssertions;
using Koan.Storage.Streams;

namespace Koan.Storage.Core.Tests.Specs;

/// <summary>
/// The content a store writes (ruling L1): one read is the store's write and the layer's hash. The hash and the length
/// exist once the content is read to its end, and never earlier.
/// </summary>
public sealed class HashedContentSpec
{
    private static readonly byte[] Payload = RandomNumberGenerator.GetBytes(200_000);
    private static readonly string PayloadSha = Convert.ToHexStringLower(SHA256.HashData(Payload));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Read_to_its_end_it_states_the_sha256_and_length_of_what_was_read(bool seekable)
    {
        await using var content = new HashedContent(seekable ? new MemoryStream(Payload) : new OneWay(Payload));

        content.Expected.Should().Be(seekable ? Payload.Length : null);
        await content.CopyToAsync(Stream.Null, TestContext.Current.CancellationToken);

        content.Ended.Should().BeTrue();
        content.Sha256.Should().Be(PayloadSha);
        content.Length.Should().Be(Payload.Length);
    }

    [Fact]
    public async Task Before_its_end_the_hash_and_length_throw()
    {
        await using var content = new HashedContent(new OneWay(Payload));
        await content.ReadExactlyAsync(new byte[1000], TestContext.Current.CancellationToken);

        content.Ended.Should().BeFalse();
        ((Func<string>)(() => content.Sha256)).Should().Throw<InvalidOperationException>();
        ((Func<long>)(() => content.Length)).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public async Task A_stated_length_ends_the_content_at_its_last_byte_without_a_further_read()
    {
        await using var content = new HashedContent(new MemoryStream(Payload));
        await content.ReadExactlyAsync(new byte[Payload.Length], TestContext.Current.CancellationToken);

        content.Sha256.Should().Be(PayloadSha, "a store that sends the stated length reads exactly that many bytes");
    }

    [Fact]
    public void Empty_content_with_a_stated_length_is_ended_before_any_read()
    {
        using var content = new HashedContent(new MemoryStream([]));

        content.Length.Should().Be(0);
        content.Sha256.Should().Be(Convert.ToHexStringLower(SHA256.HashData([])));
    }

    [Fact]
    public async Task Disposing_it_leaves_the_callers_stream_open()
    {
        var source = new MemoryStream(Payload);
        await using (var content = new HashedContent(source))
            await content.CopyToAsync(Stream.Null, TestContext.Current.CancellationToken);

        source.CanRead.Should().BeTrue();
    }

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
