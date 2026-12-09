using Xunit;

[assembly: AssemblyFixture(typeof(Koan.Tenancy.Tests.Support.ClosedTenancyHost))]

namespace Koan.Tenancy.Tests.Support;

/// <summary>
/// The one host the Closed-posture specs share (the T6 law: one host per shape, rows kept apart by data). It is a real
/// <c>AddKoan()</c> boot on the SQLite store with Koan.Tenancy referenced and the posture closed. A spec that proves
/// something the host keeps outside its rows (what boot does, a different posture, environment or adapter) boots its own
/// <see cref="TenancyRuntimeFixture"/>; every other spec takes this one, binds it, and isolates by partition and tenant.
/// </summary>
public sealed class ClosedTenancyHost : IAsyncLifetime
{
    internal TenancyRuntimeFixture Runtime { get; private set; } = null!;

    public async ValueTask InitializeAsync()
        => Runtime = await TenancyRuntimeFixture.Create(
            extraSettings: new Dictionary<string, string?> { ["Koan:Tenancy:Posture"] = "Closed" });

    public ValueTask DisposeAsync() => Runtime.DisposeAsync();
}
