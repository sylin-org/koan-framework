using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;

namespace AotRelational;

/// <summary>A <see cref="Guid"/>-keyed Entity whose rows expire: the TTL purge reaches its repository by key erasure.</summary>
[Storage(Name = "aot_sessions", Layout = StorageLayout.Document)]
public sealed class AotSession : Entity<Guid>
{
    [Ttl]
    public DateTimeOffset ExpiresAt { get; set; }

    public string Token { get; set; } = string.Empty;
}
