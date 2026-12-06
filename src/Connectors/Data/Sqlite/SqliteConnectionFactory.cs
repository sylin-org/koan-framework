using System.Data.Common;
using Koan.Data.Core.Configuration;

namespace Koan.Data.Connector.Sqlite;

internal sealed class SqliteConnectionFactory(
    IServiceProvider services,
    SqliteProvider factory,
    SqliteConnector connector) : IDataProviderConnectionFactory
{
    public bool CanHandle(string provider) => SqliteProvider.HandlesProvider(provider);
    public DbConnection Create(string connectionString) => connector.CreateConnection(connectionString, "Direct");
    public DbConnection Create(string connectionString, string source) => connector.CreateConnection(connectionString, source);
    public string? ResolveConnectionString(string source) => factory.ResolveRoute(services, source).Route.ConnectionString;
}
