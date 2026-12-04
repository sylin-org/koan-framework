namespace Koan.AI.Connector.ComfyUi.Infrastructure;

internal static class Constants
{
    public const string Section = "Koan:Ai:ComfyUi";

    public static class Configuration
    {
        public const string ConnectionStringName = "ComfyUi";
        public const string Endpoint = Section + ":Endpoint";
    }

    public static class Discovery
    {
        public const int DefaultPort = 8188;
        public const string SystemStatsPath = "/system_stats";
        public const string Localhost = "localhost";
        public const string WellKnownServiceName = "comfyui";
    }

    public static class Adapter
    {
        public const string Type = "comfyui";
        public const string Name = "ComfyUI AI Provider";
        public const string SetupHint = "Start ComfyUI or configure Koan:Ai:ComfyUi:Endpoint or ConnectionStrings:ComfyUi.";
        public const string PromptPath = "prompt";
        public const string HistoryPath = "history";
        public const string ViewPath = "view";
        public const string UploadImagePath = "upload/image";
        public const string UploadImageField = "image";
        public const string OutputImageType = "output";
        public const string ExecutionError = "error";
        public const string CheckpointsPath = "object_info/CheckpointLoaderSimple";
    }

    public static class Defaults
    {
        public const string Checkpoint = "v1-5-pruned-emaonly.safetensors";
        public const int Width = 1024;
        public const int Height = 1024;
        public const int Steps = 20;
        public const double Guidance = 7.0;
        public const int PollIntervalMs = 250;
        public const int MinimumPollIntervalMs = 10;
        public const int TimeoutSeconds = 180;
        public const int Priority = 55;
    }

    public static class LogActions
    {
        public const string Discovery = "comfyui.discovery";
    }
}
