using System.Data.Common;
using Koan.Data.Core.Configuration;
using Koan.Data.Relational.Npgsql;

namespace Koan.Data.Connector.Cockroach;

internal sealed class CockroachConnectionFactory(NpgsqlConnector connector) : IDataProviderConnectionFactory
{
    public bool CanHandle(string provider) =>
        string.Equals(provider, Infrastructure.Constants.Provider, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(provider, Infrastructure.Constants.Alias, StringComparison.OrdinalIgnoreCase);

    public DbConnection Create(string connectionString) => connector.CreateConnection(connectionString);
}
