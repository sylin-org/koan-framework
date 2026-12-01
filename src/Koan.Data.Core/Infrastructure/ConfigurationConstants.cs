namespace Koan.Data.Core.Infrastructure;

internal static class ConfigurationConstants
{
    public const string Section = "Koan:Data";

    public static class Sources
    {
        public const string Section = ConfigurationConstants.Section + ":Sources";
        public const string Adapter = "Adapter";
        public const string Connection = "ConnectionString";
        public const string StorageLifecycle = "StorageLifecycle";
        public const string Access = "Access";
        public const string ReadLanes = "ReadLanes";

        /// <summary>The source's storage layout overlay (DATA-0183): <c>Document</c> or <c>Columns</c>.</summary>
        public const string Layout = "Layout";

        /// <summary>The source's read-only overlay (DATA-0183): <c>true</c> or <c>false</c>. Never loosens Access.</summary>
        public const string ReadOnly = "ReadOnly";

        /// <summary>
        /// Builds "Koan:Data:Sources:{sourceName}".
        /// </summary>
        public static string ForSource(string sourceName) => $"{Section}:{sourceName}";

        /// <summary>
        /// Builds "Koan:Data:Sources:{sourceName}:{providerId}:ConnectionString".
        /// </summary>
        public static string ConnectionString(string sourceName, string providerId) =>
            $"{Section}:{sourceName}:{providerId}:ConnectionString";

        /// <summary>
        /// Builds "Koan:Data:Sources:{sourceName}:{providerId}:{settingKey}".
        /// </summary>
        public static string Setting(string sourceName, string providerId, string settingKey) =>
            $"{Section}:{sourceName}:{providerId}:{settingKey}";
    }

    public static class Adapter
    {
        /// <summary>
        /// Builds "Koan:Data:{providerId}:ConnectionString".
        /// </summary>
        public static string ConnectionString(string providerId) =>
            $"{ConfigurationConstants.Section}:{providerId}:ConnectionString";

        /// <summary>
        /// Builds "Koan:Data:{providerId}:{settingKey}".
        /// </summary>
        public static string Setting(string providerId, string settingKey) =>
            $"{ConfigurationConstants.Section}:{providerId}:{settingKey}";
    }

    public static class Readiness
    {
        public const string Policy = Section + ":Readiness:Policy";
        public const string Timeout = Section + ":Readiness:Timeout";

        public static string PolicyForProvider(string provider) => $"{Section}:{provider}:Readiness:Policy";
        public static string TimeoutForProvider(string provider) => $"{Section}:{provider}:Readiness:Timeout";
        public static string GatingForProvider(string provider) => $"{Section}:{provider}:Readiness:EnableReadinessGating";
    }
}
