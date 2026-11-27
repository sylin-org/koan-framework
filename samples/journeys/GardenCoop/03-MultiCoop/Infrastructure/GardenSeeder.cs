using System.Security.Cryptography;
using System.Text;
using GardenCoop.Models;
using Koan.Data.Core;
using Koan.Identity;
using Koan.Tenancy;
using Microsoft.Extensions.Logging;

namespace GardenCoop.Infrastructure;

public static class GardenSeeder
{
    public const string RiversideTenantId = "riverside";
    public const string HilltopTenantId = "hilltop";

    private static readonly (string Id, string Name)[] Tenants =
        [(RiversideTenantId, "Riverside Co-op"), (HilltopTenantId, "Hilltop Co-op")];

    private static readonly (string Id, string DisplayName)[] Identities =
    [
        ("riley", "Riley (Riverside)"),
        ("mara", "Mara (Riverside)"),
        ("devon", "Devon (Hilltop)"),
        ("admin", "Co-op Coordinator")
    ];

    private static readonly (string TenantId, string IdentityId, string[] Roles)[] Memberships =
    [
        (RiversideTenantId, "riley", ["steward", "member"]),
        (RiversideTenantId, "mara", ["member"]),
        (HilltopTenantId, "devon", ["steward", "member"]),
        (RiversideTenantId, "admin", ["steward", "admin"]),
        (HilltopTenantId, "admin", ["steward", "admin"])
    ];

    public static async Task EnsureSampleData(ILogger logger, CancellationToken ct = default)
    {
        using (Tenant.None())
            await EnsureTenantsAndIdentities(logger, ct);

        await SeedCoop(RiversideTenantId, "Riverside Co-op", logger, ct,
            [("Riley", "+1-555-0101"), ("Mara", "+1-555-0102"), ("Sage", "+1-555-0103")],
            [("Bed 1", 0, "Morning sun—herbs and lettuces."), ("Bed 2", 1, "Shade tolerant greens; rotate weekly."), ("Bed 3", 2, "Tomatoes + peppers; dries out fastest.")],
            [("riverside-sensor-1", "Riverside Sensor 1", 0, -4), ("riverside-sensor-2", "Riverside Sensor 2", 1, -3), ("riverside-sensor-3", "Riverside Sensor 3", 2, -1)],
            [(0, 28.5, 23.8, -4), (2, 18.0, 26.1, -2), (2, 17.2, 25.7, -1)]);

        await SeedCoop(HilltopTenantId, "Hilltop Co-op", logger, ct,
            [("Devon", "+1-555-0201"), ("Nora", "+1-555-0202")],
            [("Terrace A", 0, "South-facing sweet corn and basil."), ("Terrace B", 1, "Raised strawberry beds.")],
            [("hilltop-sensor-1", "Hilltop Sensor 1", 0, -2), ("hilltop-sensor-2", "Hilltop Sensor 2", 1, -1)],
            [(0, 31.4, 22.0, -2), (1, 29.0, 21.5, -1)]);
    }

    private static async Task EnsureTenantsAndIdentities(ILogger logger, CancellationToken ct)
    {
        foreach (var (id, name) in Tenants)
        {
            if (await TenantRecord.Get(id, ct) is null)
                await new TenantRecord { Id = id, Code = id, Name = name }.Save(ct);
        }

        foreach (var (id, displayName) in Identities)
        {
            if (await Koan.Identity.Identity.Get(id, ct) is null)
                await new Koan.Identity.Identity { Id = id, DisplayName = displayName, Status = IdentityStatus.Active }.Save(ct);

            var keyHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)));
            var linkId = ExternalIdentityLink.KeyFor(id, "dev", keyHash);
            if (await ExternalIdentityLink.Get(linkId, ct) is null)
                await new ExternalIdentityLink { Id = linkId, IdentityId = id, Provider = "dev", ProviderKeyHash = keyHash }.Save(ct);
        }

        foreach (var (tenantId, identityId, roles) in Memberships)
        {
            var id = Membership.KeyFor(tenantId, identityId);
            if (await Membership.Get(id, ct) is null)
                await new Membership { Id = id, TenantId = tenantId, IdentityId = identityId, Roles = [.. roles] }.Save(ct);
        }

        logger.LogInformation("Ensured tenants ({Riverside}, {Hilltop}) and dev persona memberships.", RiversideTenantId, HilltopTenantId);
    }

    private static async Task SeedCoop(
        string tenantId,
        string displayName,
        ILogger logger,
        CancellationToken ct,
        (string Name, string Phone)[] memberDefs,
        (string Name, int MemberIndex, string Notes)[] plotDefs,
        (string Id, string Name, int PlotIndex, int HoursAgo)[] sensorDefs,
        (int Index, double Humidity, double TempC, int HoursAgo)[] readingDefs)
    {
        using var _ = Tenant.Use(tenantId);
        if (await Plot.Count > 0) return;

        logger.LogInformation("Planting starter plots for {Coop}.", displayName);
        var now = DateTimeOffset.UtcNow;

        var members = new List<Member>(memberDefs.Length);
        foreach (var (name, phone) in memberDefs)
            members.Add(await new Member { DisplayName = name, Phone = phone }.Save(ct));

        var plots = new List<Plot>(plotDefs.Length);
        foreach (var (name, memberIdx, notes) in plotDefs)
            plots.Add(await new Plot { Name = name, MemberId = members[memberIdx].Id, Notes = notes }.Save(ct));

        var caps = SensorCapabilities.SoilHumidity | SensorCapabilities.Temperature;
        var sensors = new List<Sensor>(sensorDefs.Length);
        foreach (var (id, name, plotIdx, hoursAgo) in sensorDefs)
            sensors.Add(await new Sensor { Id = id, DisplayName = name, PlotId = plots[plotIdx].Id, Capabilities = caps, LastSeenAt = now.AddHours(hoursAgo) }.Save(ct));

        foreach (var (idx, humidity, tempC, hoursAgo) in readingDefs)
            await new Reading { SensorId = sensors[idx].Id, PlotId = plots[idx].Id, SoilHumidity = humidity, TemperatureC = tempC, SampledAt = now.AddHours(hoursAgo) }.Save(ct);
    }
}
