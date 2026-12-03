using Koan.Data.Abstractions.Naming;

namespace Koan.Data.Connector.Redis;

public sealed class RedisOptions
{
    public int Database { get; set; }
    public int MaxQueryEntries { get; set; } = Infrastructure.Constants.MaximumQueryEntries;
    public int MaxBulkEntries { get; set; } = Infrastructure.Constants.MaximumBulkEntries;
    public StorageNamingStyle NamingStyle { get; set; } = StorageNamingStyle.EntityType;
    public string Separator { get; set; } = "_";
}
