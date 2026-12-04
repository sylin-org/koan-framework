namespace Koan.AI.Connector.Ollama.Infrastructure;

internal static class Constants
{
    public const string Section = "Koan:Ai:Ollama";

    public static class Configuration
    {
        public const string ConnectionStringName = "Ollama";
        public const string Endpoints = Section + ":Endpoints";
    }

    public static class Defaults
    {
        public const string Model = "llama3.2";
        public const int Priority = 50;
        public const int MaxConcurrentRequests = 3;

        /// <summary>A local model may load before it answers, so a call may take longer than a cloud call.</summary>
        public const int RequestTimeoutSeconds = 300;
    }

    public static class Discovery
    {
        public const int DefaultPort = 11434;
        public const string ModelsPath = "/api/tags";
        public const string HostDocker = "host.docker.internal";
        public const string Localhost = "localhost";
        public const string WellKnownServiceName = "ollama";
    }

    /// <summary>Ollama's native routes, relative to the server's address.</summary>
    public static class Adapter
    {
        public const string Type = "ollama";
        public const string ChatPath = "api/chat";
        public const string EmbedPath = "api/embed";
        public const string TagsPath = "api/tags";
        public const string LatestTag = ":latest";
        public const string PullPath = "api/pull";
        public const string DeletePath = "api/delete";
        public const string SetupHint =
            "Check that Ollama is running at the configured endpoint (Koan:Ai:Ollama:Endpoints or ConnectionStrings:Ollama).";
    }
}
