using Koan.Cache.Abstractions;

namespace Koan.Cache.Adapter.Redis.Infrastructure;

internal static class Constants
{
    internal const string ProviderId = "redis";
    internal const string ReferenceIdentity = "Koan.Cache.Adapter.Redis";
    internal const int ProviderPriority = 100;

    internal static class Configuration
    {
        internal const string Section = CacheConstants.Configuration.Redis.Section;
    }
}
