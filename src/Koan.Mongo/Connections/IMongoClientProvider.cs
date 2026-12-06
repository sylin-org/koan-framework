using Koan.Core.Concurrency;
using MongoDB.Driver;

namespace Koan.Mongo;

/// <summary>Provides pooled, host-owned <see cref="MongoClient"/> instances per configured route.</summary>
public interface IMongoClientProvider
{
    /// <summary>The host's resolved default MongoDB connection string, or <c>auto</c> before discovery.</summary>
    string DefaultConnectionString { get; }

    /// <summary>Returns the held <see cref="MongoClient"/> for the default MongoDB route.</summary>
    MongoClient GetDefault();

    /// <summary>Returns the held <see cref="MongoClient"/> for <paramref name="connectionString"/>.</summary>
    MongoClient GetClient(string connectionString);

    /// <summary>Returns an <see cref="IMongoDatabase"/> using the held client for <paramref name="connectionString"/>.</summary>
    IMongoDatabase GetDatabase(string? connectionString, string databaseName);

    /// <summary>Lends a leased <see cref="MongoClient"/> for <paramref name="connectionString"/>.</summary>
    ValueTask<BoundedMemo<string, MongoClient>.Lease> Rent(string? connectionString = null, CancellationToken ct = default);

    /// <summary>Sends a lightweight <c>ping</c> against <paramref name="databaseName"/> on <paramref name="connectionString"/>.</summary>
    Task Ping(string? connectionString, string databaseName, CancellationToken ct = default);
}
