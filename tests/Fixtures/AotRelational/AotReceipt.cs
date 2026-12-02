using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;
using Koan.Data.SoftDelete;

namespace AotRelational;

/// <summary>
/// A soft-deleted, <see cref="Guid"/>-keyed Entity. Its deletion discriminator is an isolation axis, so the boot
/// pre-flight and <c>DataAxis.Explain</c> evaluate it through the key-erased scope diagnostics.
/// </summary>
[SoftDelete]
[Storage(Name = "aot_receipts", Layout = StorageLayout.Document)]
public sealed class AotReceipt : Entity<Guid>
{
    public string Reference { get; set; } = string.Empty;

    public AotStage Stage { get; set; }
}
