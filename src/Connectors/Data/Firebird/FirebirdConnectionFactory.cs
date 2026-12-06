using System.Data.Common;
using Koan.Data.Core.Configuration;

namespace Koan.Data.Connector.Firebird;

internal sealed class FirebirdConnectionFactory(FirebirdConnector connector) : IDataProviderConnectionFactory
{
    public bool CanHandle(string provider) =>
        string.Equals(provider, Infrastructure.Constants.Provider, StringComparison.OrdinalIgnoreCase);

    public DbConnection Create(string connectionString) =>
        connector.CreateConnection(connectionString);
}
