using System.Reflection;
using System.Runtime.CompilerServices;
using Koan.Data.Core.Routing;
using Xunit;

namespace Koan.Tests.Data.Core.Specs.Architecture;

/// <summary>
/// ARCH-0152 M1c: a pillar consumes the published binding and operation ports, never Core's implementation
/// types. The compiler enforces the types; this guards the assembly-level shortcut that would bypass it.
/// </summary>
public sealed class NoPillarInternalsSpec
{
    [Fact]
    public void Data_core_grants_no_internals_to_a_pillar_assembly()
    {
        var granted = typeof(SourceBindings).Assembly
            .GetCustomAttributes<InternalsVisibleToAttribute>()
            .Select(static attribute => attribute.AssemblyName.Split(',')[0])
            .ToHashSet(StringComparer.Ordinal);

        Assert.DoesNotContain("Koan.Data.Vector", granted);
    }
}
