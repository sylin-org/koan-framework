using Koan.Data.Core.Model;
using Koan.Storage.Model;

namespace Koan.Storage.Connector.S3.Tests.HostSpecs;

/// <summary>A business record that owns one file: the STOR-0012 owned-BlobRef shape, stored on S3.</summary>
public class S3Dossier : Entity
{
    public string Title { get; set; } = "";

    public BlobRef? Document { get; set; }
}
