using Koan.Communication.AdapterSurface;

namespace Koan.Communication.Tests.Specs;

/// <summary>The process-local floor adapter against the shared messaging conformance.</summary>
public sealed class InProcessConformance : CommunicationAdapterConformance
{
    protected override string AdapterId => "in-process";

    protected override string AssuranceName => "process-memory";
}
