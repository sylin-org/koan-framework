namespace Koan.Cache.Abstractions;

public static class CacheConstants
{
    public static class Capabilities
    {
        /// <summary>Stable identity for Entity-scoped cache policy and entry behavior.</summary>
        public const string Entity = "koan.cache.entity";
    }

    /// <summary>Every cache setting lives under one root, <c>Koan:Cache</c>; each store's under
    /// <c>Koan:Cache:Adapters:{store}</c>.</summary>
    public static class Configuration
    {
        public const string Section = "Koan:Cache";
        public const string Provider = Section + ":Provider";
        public const string LocalProvider = Section + ":LocalProvider";
        public const string RemoteProvider = Section + ":RemoteProvider";
        public const string CoherenceMode = Section + ":CoherenceMode";
        public const string DefaultRegion = "default";
        public const string DefaultSingleflightTimeout = Section + ":DefaultSingleflightTimeout";
        public const string DefaultRegionKey = Section + ":DefaultRegion";
        public const string DefaultTier = Section + ":DefaultTier";
        public const string DefaultTtlSeconds = Section + ":DefaultTtlSeconds";
        public const string DefaultL1TtlSeconds = Section + ":DefaultL1TtlSeconds";
        public const string BroadcastInvalidationByDefault = Section + ":BroadcastInvalidationByDefault";
        public const string Adapters = Section + ":Adapters";

        public static class Redis
        {
            public const string Section = Adapters + ":Redis";
            // Endpoint configuration belongs to the shared Koan.Redis backend.
            public const string Channel = Section + ":Channel";
            public const string ChannelName = Section + ":ChannelName";
        }

        public static class Memory
        {
            public const string Section = Adapters + ":Memory";
            public const string TagIndexCapacity = Section + ":TagIndexCapacity";
        }
    }

    public static class ContentTypes
    {
        public const string Json = "application/json";
        public const string String = "text/plain; charset=utf-8";
        public const string Binary = "application/octet-stream";
    }

    public static class Metadata
    {
        public const string AbsoluteExpiration = "cache:absolute-expiration";
        public const string StaleUntil = "cache:stale-until";
        public const string ScopeId = "cache:scope-id";
        public const string Region = "cache:region";
    }
}
