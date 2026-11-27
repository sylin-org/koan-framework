namespace Koan.AI.Web;

internal static class Constants
{
    internal static class Configuration
    {
        public const string Section = "Koan:AI:Web";
    }

    internal static class Routes
    {
        public const string Base = "ai";
        public const string Health = "health";
        public const string Chat = "chat";
        public const string ChatStream = "chat/stream";
        public const string Embeddings = "embeddings";
        public const string Adapters = "adapters";
        public const string Models = "models";
        public const string Capabilities = "capabilities";
        public const string AdapterModelInstall = "adapters/{adapterId}/models/install";
        public const string AdapterModelRefresh = "adapters/{adapterId}/models/refresh";
        public const string AdapterModelFlush = "adapters/{adapterId}/models/flush";
        public const string Ocr = "ocr";
        public const string Sources = "sources";
        public const string SourcesSelect = "sources/select";
    }
}
