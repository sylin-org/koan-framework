namespace Koan.Storage.Connector.S3.Tests.HostSpecs;

[CollectionDefinition(Name)]
public sealed class S3HostCollection : ICollectionFixture<S3HostFixture>
{
    public const string Name = "s3-host";
}
