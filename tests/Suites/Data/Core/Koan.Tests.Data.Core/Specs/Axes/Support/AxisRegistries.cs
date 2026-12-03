using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Core.Axes;
using Koan.Data.Core.Pipeline;

namespace Koan.Data.Axes.Tests.Support;

/// <summary>Reset the current composition's host-owned declaration catalogs and field-ownership ledger.</summary>
internal static class AxisRegistries
{
    public static void ResetAll()
    {
        ManagedFieldRegistry.Reset();
        OperationOverrideRegistry.Reset();
        DataAxisExpander.ResetForTesting();
    }
}
