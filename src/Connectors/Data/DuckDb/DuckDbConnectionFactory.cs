using System.Data.Common;
using Koan.Data.Core.Configuration;

namespace Koan.Data.Connector.DuckDb;

internal sealed class DuckDbConnectionFactory(
    IServiceProvider services,
    DuckDbProvider factory,
    DuckDbConnector connector) : IDataProviderConnectionFactory
{
    public bool CanHandle(string provider) => DuckDbProvider.HandlesProvider(provider);
    public DbConnection Create(string connectionString) => connector.CreateConnection(connectionString, "Direct");
    public DbConnection Create(string connectionString, string source) => connector.CreateConnection(connectionString, source);
    public string? ResolveConnectionString(string source) => factory.ResolveRoute(services, source).Route.ConnectionString;
}
