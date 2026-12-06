using System.Data.Common;
using Koan.Data.Core.Configuration;
using Koan.Data.Relational.Npgsql;

namespace Koan.Data.Connector.Postgres;

internal sealed class PostgresConnectionFactory(NpgsqlConnector connector) : IDataProviderConnectionFactory
{
    public bool CanHandle(string provider) =>
        string.Equals(provider, Infrastructure.Constants.Provider, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(provider, "postgresql", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(provider, "npgsql", StringComparison.OrdinalIgnoreCase);

    public DbConnection Create(string connectionString) => connector.CreateConnection(connectionString);
}
