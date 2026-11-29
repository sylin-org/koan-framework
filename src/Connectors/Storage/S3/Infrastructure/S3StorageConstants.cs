namespace Koan.Storage.Connector.S3.Infrastructure;

public static class S3StorageConstants
{
    public const string ProviderName = "s3";

    public static class Configuration
    {
        public const string Section = "Koan:Storage:Providers:S3";

        public static class Keys
        {
            public const string Endpoint = nameof(Endpoint);
            public const string AccessKey = nameof(AccessKey);
            public const string SecretKey = nameof(SecretKey);
            public const string BucketPrefix = nameof(BucketPrefix);
            public const string UseSsl = nameof(UseSsl);
            public const string Region = nameof(Region);
            public const string MossEndpoint = nameof(MossEndpoint);
            public const string ReplicaSet = nameof(ReplicaSet);
            public const string CaCertificatePath = nameof(CaCertificatePath);
            public const string AutoCreateBuckets = nameof(AutoCreateBuckets);
            public const string DiscoverEmulator = nameof(DiscoverEmulator);
        }
    }

    internal static class Defaults
    {
        public const string ContentType = "application/octet-stream";
        public const int MossPresignTimeoutSeconds = 10;

        /// <summary>Lifetime of the internal query-signed URL a ranged read is issued through.</summary>
        public const int RangeReadPresignSeconds = 60;

        /// <summary>Signature Version 4 caps a presigned URL at seven days.</summary>
        public const int MaxPresignSeconds = 7 * 24 * 60 * 60;

        /// <summary>The application code Koan reports before an application names itself.</summary>
        public const string UnnamedApplicationCode = "koan-app";
    }

    internal static class Provenance
    {
        public const string Emulator = "Emulator";
        public const string Presign = "Presign";
    }

    internal static class Logging
    {
        public const string Configuration = "storage.s3.config";
        public const string Discovery = "storage.s3.discovery";
        public const string Request = "storage.s3.request";
    }
}
