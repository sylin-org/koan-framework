using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;

namespace Koan.Data.Abstractions;

/// <summary>Optional native counterpart binding. Called under the target Data scope before candidate reads.</summary>
public interface ICounterpartQueryRepository
{
    /// <summary>Capture the physical target of <paramref name="container"/> without reading candidates. Reject unsupported
    /// identity or storage shapes.</summary>
    CounterpartQueryTarget BindCounterpartTarget(ContainerName container);
}
