namespace Koan.Mongo.Infrastructure;

internal static class Constants
{
    internal static class Configuration
    {
        internal const string Auto = "auto";
        internal const string ZenGardenPrefix = "zen-garden://";
        internal const string Section = "Koan:Mongo";
        internal const string ConnectionString = Section + ":ConnectionString";
        internal const string DisableAutoDetection = Section + ":DisableAutoDetection";
        internal const string StandardConnectionString = "ConnectionStrings:Mongo";

        internal const string DataSection = "Koan:Data:Mongo";
        internal const string DataConnectionString = DataSection + ":ConnectionString";
        internal const string DefaultSourceConnectionString = "Koan:Data:Sources:Default:mongo:ConnectionString";
    }

    internal static class Discovery
    {
        internal const string ServiceName = "mongo";
        internal const string WellKnownServiceName = "mongodb";
        internal const string MongoUrls = "MONGO_URLS";
        internal const string MongoDbUrls = "MONGODB_URLS";
        internal const int DefaultPort = 27017;
    }
}
