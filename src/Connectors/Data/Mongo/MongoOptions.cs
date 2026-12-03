using System.ComponentModel.DataAnnotations;
using Koan.Data.Abstractions.Naming;

namespace Koan.Data.Connector.Mongo;

public sealed class MongoOptions
{
    [Required]
    public string ConnectionString { get; set; } = Infrastructure.Constants.Configuration.Auto;

    [Required]
    public string Database { get; set; } = "Koan";

    public Func<Type, string>? CollectionName { get; set; }
    public StorageNamingStyle NamingStyle { get; set; } = StorageNamingStyle.FullNamespace;
    public string Separator { get; set; } = ".";
}
