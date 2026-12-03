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
            public const string CaCertificatePath = nameof(CaCertificatePath);
            public const string AllowProductionProvisioning = nameof(AllowProductionProvisioning);
            public const string DiscoverEmulator = nameof(DiscoverEmulator);
        }
    }

    /// <summary>The user metadata that carries an object's key as the caller gave it.</summary>
    internal const string GivenNameMetadata = "x-amz-meta-koan-name";

    /// <summary>The query parameters of a signed URL that never reach a capture.</summary>
    internal static readonly IReadOnlyList<string> SignedQueryKeys =
        ["X-Amz-Signature", "X-Amz-Credential", "X-Amz-Security-Token"];

    /// <summary>A temporary credential's session token header.</summary>
    internal const string SecurityTokenHeader = "X-Amz-Security-Token";

    internal static class Defaults
    {
        public const string ContentType = "application/octet-stream";

        /// <summary>The bound on one call to the store, the SDK's included, until its response headers arrive.</summary>
        public const int RequestTimeoutSeconds = 100;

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
