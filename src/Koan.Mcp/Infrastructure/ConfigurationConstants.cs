namespace Koan.Mcp.Infrastructure;

internal static class ConfigurationConstants
{
    public const string Section = "Koan:Mcp";

    public static class Keys
    {
        public const string EnableStdioTransport = nameof(EnableStdioTransport);
        public const string EnableStreamableHttpTransport = nameof(EnableStreamableHttpTransport);
        public const string RequireAuthentication = nameof(RequireAuthentication);
        public const string HttpRoute = nameof(HttpRoute);
        public const string MaxRequestBodyBytes = nameof(MaxRequestBodyBytes);
        public const string CallTimeoutSeconds = nameof(CallTimeoutSeconds);
        public const string MaxConcurrentCalls = nameof(MaxConcurrentCalls);
        public const string PublishCapabilityEndpoint = nameof(PublishCapabilityEndpoint);
        public const string AllowedEntities = nameof(AllowedEntities);
        public const string DeniedEntities = nameof(DeniedEntities);
        public const string Exposure = nameof(Exposure);
    }

    /// <summary>
    /// Builds full configuration path: "Koan:Mcp:{key}".
    /// </summary>
    public static string FullKey(string key) => $"{Section}:{key}";
}
