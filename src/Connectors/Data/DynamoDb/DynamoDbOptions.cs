using System.ComponentModel.DataAnnotations;
using Koan.Core.Adapters;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Adapters.Configuration;
using Koan.Data.Connector.DynamoDb.Infrastructure;

namespace Koan.Data.Connector.DynamoDb;

/// <summary>
/// Typed configuration bound from <c>Koan:Data:DynamoDb</c>. A source's connection string wins over these
/// values; with neither, a running AWS Emulator may be adopted (gated), and otherwise the AWS SDK's own
/// region and credential chain applies, so real AWS works with no Koan-specific configuration.
/// </summary>
public sealed class DynamoDbOptions : IAdapterOptions
{
    /// <summary>
    /// <c>auto</c>, a bare <c>https://</c> endpoint, or the shared key/value form
    /// <c>Endpoint=..;AccessKey=..;SecretKey=..;Region=..;CaCertificatePath=..</c>.
    /// </summary>
    [Required]
    public string ConnectionString { get; set; } = Constants.Auto;

    /// <summary>A custom service endpoint (an AWS Emulator, a VPC endpoint). Null means the regional AWS endpoint.</summary>
    public string? Endpoint { get; set; }

    public string? AccessKey { get; set; }
    public string? SecretKey { get; set; }

    /// <summary>The AWS region; with a custom endpoint it is the SigV4 signing region.</summary>
    public string? Region { get; set; }

    /// <summary>A PEM root the HTTPS endpoint chains to, trusted in addition to the system roots.</summary>
    public string? CaCertificatePath { get; set; }

    /// <summary>Adopt a locally running AWS Emulator when nothing else says where DynamoDB is.</summary>
    public bool DiscoverEmulator { get; set; } = true;

    /// <summary>The emulator's file root; null means <c>~/.aws/emulator</c>.</summary>
    public string? EmulatorDirectory { get; set; }

    /// <summary>Consent for emulator adoption in Production, where it is refused by default.</summary>
    public bool AllowEmulatorDiscoveryInProduction { get; set; }

    /// <summary>The table-name prefix every entity container resolves under.</summary>
    public string TablePrefix { get; set; } = Constants.DefaultTablePrefix;

    /// <summary>The most items one Scan-backed query or count may materialize before it refuses.</summary>
    public int MaxScanItems { get; set; } = Constants.Limits.MaximumScanItems;

    public StorageNamingStyle NamingStyle { get; set; } = StorageNamingStyle.HashedNamespace;
    public string Separator { get; set; } = Constants.Naming.Separator;
    public IAdapterReadinessConfiguration Readiness { get; set; } = new AdapterReadinessConfiguration();
}
