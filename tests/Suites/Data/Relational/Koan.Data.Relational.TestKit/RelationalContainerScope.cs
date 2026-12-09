using AwesomeAssertions;
using Koan.Data.AdapterSurface.TestKit;
using Koan.Data.Core;
using Koan.Data.Core.Model;

namespace Koan.Data.Relational.TestKit;

/// <summary>
/// ARCH-0101 §3: a Container scope dimension becomes a storage-name particle, and the framework routes each tenant's rows
/// to its OWN physical table, so isolation is by CONTAINER, not by row filter. No tenancy module, no managed field: just a
/// declared dimension.
/// </summary>
public static class RelationalContainerScope
{
    private static readonly AsyncLocal<string?> _tenant = new();

    public sealed class ContainerDoc : Entity
    {
        public string Title { get; set; } = "";
    }

    public static void Declare()
        => ConformanceScope.Container("container-tenant", static () => _tenant.Value, static type => type == typeof(ContainerDoc));

    private static IDisposable Tenant(string id)
    {
        var previous = _tenant.Value;
        _tenant.Value = id;
        return new Restore(() => _tenant.Value = previous);
    }

    private sealed class Restore(Action undo) : IDisposable { public void Dispose() => undo(); }

    public static async Task AssertIsolatesByPhysicalContainer()
    {
        try
        {
            ContainerDoc a, b;
            using (Tenant("alpha")) a = await new ContainerDoc { Title = "alpha-doc" }.Save();
            using (Tenant("beta")) b = await new ContainerDoc { Title = "beta-doc" }.Save();

            // Each tenant's rows live in its OWN physical table.
            using (Tenant("alpha")) (await ContainerDoc.All()).Select(d => d.Title).Should().Equal("alpha-doc");
            using (Tenant("beta")) (await ContainerDoc.All()).Select(d => d.Title).Should().Equal("beta-doc");

            // Container-level IDOR: a get-by-id under the wrong tenant targets the wrong table, so it is not found.
            using (Tenant("beta")) (await ContainerDoc.Get(a.Id)).Should().BeNull();
            using (Tenant("alpha")) (await ContainerDoc.Get(b.Id)).Should().BeNull();

            // The host (no tenant) resolves a THIRD container (the bare name) and sees neither tenant's rows.
            (await ContainerDoc.All()).Should().BeEmpty();
        }
        finally
        {
            _tenant.Value = null;
        }
    }
}
