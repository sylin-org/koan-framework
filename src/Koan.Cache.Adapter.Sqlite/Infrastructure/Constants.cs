using Koan.Cache.Abstractions;

namespace Koan.Cache.Adapter.Sqlite.Infrastructure;

internal static class Constants
{
    internal const string ProviderId = "sqlite";
    internal const int ProviderPriority = 50;

    internal static class Configuration
    {
        internal const string Section = CacheConstants.Configuration.Adapters + ":Sqlite";
        internal const string DatabasePath = Section + ":DatabasePath";
        // Where the database lives under .koan when DatabasePath is unset or "auto" (LocalRoute applies it).
        internal const string DefaultDatabasePath = "cache/cache.db";
    }
}
