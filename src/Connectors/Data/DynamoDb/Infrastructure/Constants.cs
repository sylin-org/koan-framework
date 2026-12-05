namespace Koan.Data.Connector.DynamoDb.Infrastructure;

public static class Constants
{
    public const string Provider = "dynamodb";
    public const string DisplayName = "Amazon DynamoDB";
    public const string DefaultSource = "Default";
    public const string Auto = "auto";
    public const int Priority = 12;

    /// <summary>
    /// DynamoDB has one flat table namespace per account and region, so the route's prefix places every
    /// entity container: <c>Todo</c> lives in table <c>koan_todo_&lt;hash&gt;</c>.
    /// </summary>
    public const string DefaultTablePrefix = "koan";

    public static class Configuration
    {
        public const string Section = "Koan:Data:DynamoDb";
        public const string ConnectionString = Section + ":ConnectionString";
        public const string Endpoint = Section + ":Endpoint";
        public const string AccessKey = Section + ":AccessKey";
        public const string SecretKey = Section + ":SecretKey";
        public const string Region = Section + ":Region";
        public const string CaCertificatePath = Section + ":CaCertificatePath";
        public const string DiscoverEmulator = Section + ":DiscoverEmulator";
        public const string EmulatorDirectory = Section + ":EmulatorDirectory";
        public const string AllowEmulatorDiscoveryInProduction = Section + ":AllowEmulatorDiscoveryInProduction";
        public const string TablePrefix = Section + ":TablePrefix";
        public const string StandardConnectionStringName = "DynamoDb";
        public const string DefaultSourceAdapter = "Koan:Data:Sources:Default:Adapter";
        public const string DefaultSourceConnectionString = "Koan:Data:Sources:Default:ConnectionString";
        public const string ProviderName = "DynamoDb";
    }

    /// <summary>
    /// Keys of the connection-string form shared with the AWS Emulator fixture and the S3 connector:
    /// <c>Endpoint=https://127.0.0.1:&lt;port&gt;;AccessKey=..;SecretKey=..;Region=us-east-1;CaCertificatePath=..</c>.
    /// </summary>
    public static class ConnectionKeys
    {
        public const string Endpoint = "Endpoint";
        public const string AccessKey = "AccessKey";
        public const string SecretKey = "SecretKey";
        public const string Region = "Region";
        public const string CaCertificatePath = "CaCertificatePath";
        public const char PairSeparator = ';';
        public const char ValueSeparator = '=';
    }

    /// <summary>The attributes this adapter owns on every item.</summary>
    public static class Storage
    {
        /// <summary>Partition key: the Entity identity in its invariant string form.</summary>
        public const string Identity = "id";

        /// <summary>The whole Entity document as canonical JSON text.</summary>
        public const string Document = "doc";

        /// <summary>A per-write fence token, so guarded writes are compare-and-set on the store.</summary>
        public const string Revision = "rev";

        public const string IdentityName = "#id";
        public const string RevisionName = "#rev";
        public const string RevisionValue = ":rev";

        public const string TableNameAllowedPunctuation = "_.-";
        public const char TableSegmentSeparator = '_';
        public const string EmptyStemMarker = "k";
        public const int MinimumTableName = 3;
        public const int MaximumTableName = 255;
        public const int PrefixSegmentLength = 64;
        public const int ContainerSegmentLength = 160;
        public const int TableHashBytes = 6;
    }

    public static class Naming
    {
        public const string Separator = ".";
        public const char PartitionSeparator = '_';
        public const int MaximumIdentifierBytes = Storage.MaximumTableName;
    }

    public static class Limits
    {
        /// <summary>BatchWriteItem accepts at most 25 put/delete requests per call.</summary>
        public const int BatchWriteItems = 25;

        /// <summary>BatchGetItem accepts at most 100 keys per call.</summary>
        public const int BatchGetKeys = 100;

        public const int MaximumBatchAttempts = 8;
        public const int MaximumConditionalAttempts = 2;
        public const int MaximumClients = 8;

        /// <summary>Default bound on the items one Scan-backed query may materialize.</summary>
        public const int MaximumScanItems = 100_000;

        public static readonly TimeSpan BatchRetryBaseDelay = TimeSpan.FromMilliseconds(50);
        public static readonly TimeSpan BatchRetryMaximumDelay = TimeSpan.FromSeconds(2);
        public static readonly TimeSpan TableActivePollInterval = TimeSpan.FromMilliseconds(250);
    }

    /// <summary>The AWS Emulator's documented defaults.</summary>
    public static class Emulator
    {
        public const int DefaultPort = 9297;
        public const string LocalHost = "127.0.0.1";
    }

    /// <summary>Where a resolved route came from; reported, never derived from secrets.</summary>
    public static class Origins
    {
        public const string Configured = "configured";
        public const string AwsEmulator = "aws-emulator";
        public const string SdkDefaultChain = "sdk-default-chain";
    }

    /// <summary>Outcomes of the gated AWS Emulator adoption decision.</summary>
    public static class EmulatorOutcomes
    {
        public const string Adopted = "adopted";
        public const string Configured = "not-needed-endpoint-configured";
        public const string Disabled = "disabled";
        public const string ExplicitAwsEnvironment = "skipped-explicit-aws-environment";
        public const string RefusedInProduction = "refused-in-production";
        public const string NotFound = "none-running";
        public const string IncompleteCredentials = "found-without-credentials";
        public const string DeferredToNode = "deferred-to-node";

        /// <summary>Adoption detail when several emulators left files: {0} is how many; the lowest port is taken.</summary>
        public const string LowestOfFormat = "lowest port of {0} running";
    }

    public static class Provenance
    {
        public const string EmulatorAdoption = "DynamoDb.EmulatorAdoption";
        public const string TablePrefix = "DynamoDb.TablePrefix";
        public const string Consumer = "Koan.Data.Connector.DynamoDb.DynamoDbAdapterFactory";
    }

    public static class LogActions
    {
        public const string EmulatorDiscovery = "dynamodb.emulator.discovery";
    }
}
