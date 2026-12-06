namespace Koan.Data.Connector.CouchDb.Infrastructure;

internal static class Constants
{
    public const string Provider = "couchdb";
    public const string DisplayName = "CouchDB";
    public const int Priority = 15;
    public const string DefaultSource = "Default";
    public const string DefaultDatabase = "koan";
    public const int DefaultPort = 5984;
    public const string LocalHost = "localhost";

    public static class Configuration
    {
        public const string Section = "Koan:Data:CouchDb";
        public const string Endpoint = Section + ":Endpoint";
        public const string ConnectionString = Section + ":ConnectionString";
        public const string Database = Section + ":Database";
        public const string UserId = Section + ":UserId";
        public const string Password = Section + ":Password";
    }

    /// <summary>Reserved document fields and wire bounds this adapter owns.</summary>
    public static class Storage
    {
        public const string Identity = "_id";
        public const string Rev = "_rev";
        public const string Deleted = "_deleted";
        public const string KoanBag = "koan";
        public const int BulkChunkSize = 2000;
        public const int FindPageSize = 2000;
        public const int RequestTimeoutSeconds = 120;
    }
}
