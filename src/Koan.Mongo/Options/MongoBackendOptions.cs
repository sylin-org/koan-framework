namespace Koan.Mongo.Options;

/// <summary>Configuration options for the shared <c>Koan.Mongo</c> backend node and client pool.</summary>
public sealed class MongoBackendOptions
{
    /// <summary>The MongoDB connection string, or <c>auto</c> to resolve at node reach.</summary>
    public string ConnectionString { get; set; } = Infrastructure.Constants.Configuration.Auto;

    /// <summary>Disables automatic local/environment discovery when <c>ConnectionString</c> is <c>auto</c>.</summary>
    public bool DisableAutoDetection { get; set; }
}
