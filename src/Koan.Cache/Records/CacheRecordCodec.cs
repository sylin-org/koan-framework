using System.Buffers.Binary;
using System.Text;
using Koan.Cache.Abstractions.Primitives;

namespace Koan.Cache.Records;

/// <summary>A record as the layer reads it back: the generation it was written under, its expiry plan, its tags and its
/// value.</summary>
internal sealed record CacheRecordContent(long Generation, CacheExpiryPlan Plan, IReadOnlyList<string> Tags, CacheValue Value);

/// <summary>
/// The stored record (cache layer 5, T1): a header (format, content kind, generation, expiry plan, tags) followed by the value's
/// bytes, written once by the layer and opaque to every store. Instants are UTC ticks and windows are ticks, so the
/// header needs no serializer. A record that does not start with this format, a record from before this layer
/// included, does not decode. The generation is the store's when the record was written: a record from an earlier one
/// reads as gone (cache layer 12).
/// </summary>
internal static class CacheRecordCodec
{
    private const byte Format = 0xCA;
    private const byte Version = 2;

    private const byte HasSliding = 1;
    private const byte HasStaleFor = 2;
    private const byte HasLimit = 4;
    private const byte HasLocalTtl = 8;

    public static byte[] Encode(long generation, CacheExpiryPlan plan, IReadOnlyCollection<string> tags, CacheValue value)
    {
        var payload = value.ToBytes();
        var encodedTags = tags.Select(static tag => Encoding.UTF8.GetBytes(tag)).ToArray();
        var flags = (byte)((plan.Sliding is null ? 0 : HasSliding) | (plan.StaleFor is null ? 0 : HasStaleFor)
                           | (plan.Limit is null ? 0 : HasLimit) | (plan.LocalTtl is null ? 0 : HasLocalTtl));
        var length = 12 + 8 * BitCount(flags) + 4 + encodedTags.Sum(static tag => 4 + tag.Length) + payload.Length;

        var buffer = new byte[length];
        var span = buffer.AsSpan();
        span[0] = Format;
        span[1] = Version;
        span[2] = (byte)value.ContentKind;
        span[3] = flags;
        var at = WriteLong(span, 4, generation);
        if (plan.Sliding is { } sliding) at = WriteLong(span, at, sliding.Ticks);
        if (plan.StaleFor is { } staleFor) at = WriteLong(span, at, staleFor.Ticks);
        if (plan.Limit is { } limit) at = WriteLong(span, at, limit.UtcTicks);
        if (plan.LocalTtl is { } localTtl) at = WriteLong(span, at, localTtl.Ticks);
        BinaryPrimitives.WriteInt32LittleEndian(span[at..], encodedTags.Length);
        at += 4;
        foreach (var tag in encodedTags)
        {
            BinaryPrimitives.WriteInt32LittleEndian(span[at..], tag.Length);
            at += 4;
            tag.CopyTo(span[at..]);
            at += tag.Length;
        }

        payload.Span.CopyTo(span[at..]);
        return buffer;
    }

    /// <summary>Reads a record back; false when the bytes are not a record in this format.</summary>
    public static bool TryDecode(ReadOnlyMemory<byte> bytes, out CacheRecordContent content)
    {
        content = null!;
        var span = bytes.Span;
        if (span.Length < 16 || span[0] != Format || span[1] != Version) return false;
        if (!Enum.IsDefined((CacheContentKind)span[2])) return false;
        var kind = (CacheContentKind)span[2];
        var flags = span[3];
        var at = 4;
        if (!TryReadLong(span, ref at, out var generation) || generation < 0) return false;

        if (!TryReadSpan(span, ref at, flags, HasSliding, out var sliding)) return false;
        if (!TryReadSpan(span, ref at, flags, HasStaleFor, out var staleFor)) return false;
        DateTimeOffset? limit = null;
        if ((flags & HasLimit) != 0)
        {
            if (!TryReadLong(span, ref at, out var ticks) || ticks < DateTimeOffset.MinValue.UtcTicks || ticks > DateTimeOffset.MaxValue.UtcTicks)
                return false;
            limit = new DateTimeOffset(ticks, TimeSpan.Zero);
        }

        if (!TryReadSpan(span, ref at, flags, HasLocalTtl, out var localTtl)) return false;

        if (span.Length - at < 4) return false;
        var count = BinaryPrimitives.ReadInt32LittleEndian(span[at..]);
        at += 4;
        if (count < 0 || count > span.Length) return false;
        var tags = new string[count];
        for (var i = 0; i < count; i++)
        {
            if (span.Length - at < 4) return false;
            var length = BinaryPrimitives.ReadInt32LittleEndian(span[at..]);
            at += 4;
            if (length < 0 || span.Length - at < length) return false;
            tags[i] = Encoding.UTF8.GetString(span.Slice(at, length));
            at += length;
        }

        var payload = bytes[at..];
        var value = kind switch
        {
            CacheContentKind.String => CacheValue.FromString(Encoding.UTF8.GetString(payload.Span)),
            CacheContentKind.Json => CacheValue.FromJson(Encoding.UTF8.GetString(payload.Span)),
            _ => CacheValue.FromBytes(payload.ToArray())
        };
        content = new CacheRecordContent(generation, new CacheExpiryPlan(sliding, staleFor, limit, localTtl), tags, value);
        return true;
    }

    private static int WriteLong(Span<byte> span, int at, long value)
    {
        BinaryPrimitives.WriteInt64LittleEndian(span[at..], value);
        return at + 8;
    }

    private static bool TryReadLong(ReadOnlySpan<byte> span, ref int at, out long value)
    {
        value = 0;
        if (span.Length - at < 8) return false;
        value = BinaryPrimitives.ReadInt64LittleEndian(span[at..]);
        at += 8;
        return true;
    }

    private static bool TryReadSpan(ReadOnlySpan<byte> span, ref int at, byte flags, byte flag, out TimeSpan? value)
    {
        value = null;
        if ((flags & flag) == 0) return true;
        if (!TryReadLong(span, ref at, out var ticks) || ticks <= 0) return false;
        value = TimeSpan.FromTicks(ticks);
        return true;
    }

    private static int BitCount(byte flags) => System.Numerics.BitOperations.PopCount(flags);
}
