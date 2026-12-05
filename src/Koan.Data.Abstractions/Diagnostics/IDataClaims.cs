using Koan.Data.Abstractions.Capabilities;

namespace Koan.Data.Abstractions;

/// <summary>Minimal declaration surface through which an adapter publishes executable Data claims.</summary>
public interface IDataClaims
{
    IDataClaims Profile(string profile, string? qualifier = null, bool advertised = true);
    IDataClaims Capability(string capability, bool advertised = true);

    IDataClaims Capabilities(DataCapabilities capabilities, bool advertised = true)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        foreach (var id in capabilities.AllCapabilityIds())
            Capability(id, advertised);
        return this;
    }
}
