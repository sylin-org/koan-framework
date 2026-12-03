using System.ComponentModel.DataAnnotations;
using Koan.Data.Abstractions.Naming;

namespace Koan.Data.Connector.CouchDb;

public sealed class CouchDbOptions
{
    [Required]
    public string Endpoint { get; set; } = "auto";

    /// <summary>The database-name prefix every entity container resolves under.</summary>
    public string Database { get; set; } = Infrastructure.Constants.DefaultDatabase;
    public string? UserId { get; set; }
    public string? Password { get; set; }
    public StorageNamingStyle NamingStyle { get; set; } = StorageNamingStyle.HashedNamespace;
    public string Separator { get; set; } = ".";
}
