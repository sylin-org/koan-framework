using Koan.Data.Core.Metadata;

namespace Koan.Data.Core.Pipeline;

/// <summary>
/// Built-in write-stamp that normalizes <c>[Trim]</c>, <c>[Lowercase]</c>, and <c>[Uppercase]</c> string
/// properties in place before validation and persistence transforms, using <see cref="HygienePropertyBag"/>.
/// </summary>
internal sealed class HygieneWriteStamp(HygienePropertyBag bag) : IWriteStamp
{
    /// <summary>50 — after identity (0), before <c>[Timestamp]</c> (100) and value-protecting transforms.</summary>
    public int Priority => 50;

    public void Apply(object entity) => bag.Apply(entity);
}
