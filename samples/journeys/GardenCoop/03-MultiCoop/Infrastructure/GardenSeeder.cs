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

    public static async Task EnsureSampleData(ILogger logger, CancellationToken ct = default)
    {
        using (Tenant.None())
        {
            await EnsureTenantsAndIdentities(logger, ct);
        }

        using (Tenant.Use(RiversideTenantId))
        {
            if (await Plot.Count == 0)
            {
                await SeedRiverside(logger, ct);
            }
        }

        using (Tenant.Use(HilltopTenantId))
        {
            if (await Plot.Count == 0)
            {
                await SeedHilltop(logger, ct);
            }
        }
    }

    private static async Task EnsureTenantsAndIdentities(ILogger logger, CancellationToken ct)
    {
        if (await TenantRecord.Get(RiversideTenantId, ct) is null)
        {
            await new TenantRecord
            {
                Id = RiversideTenantId,
                Code = RiversideTenantId,
                Name = "Riverside Co-op"
            }.Save(ct);
        }

        if (await TenantRecord.Get(HilltopTenantId, ct) is null)
        {
            await new TenantRecord
            {
                Id = HilltopTenantId,
                Code = HilltopTenantId,
                Name = "Hilltop Co-op"
            }.Save(ct);
        }

        await EnsureIdentity("riley", "Riley (Riverside)", ct);
        await EnsureIdentity("mara", "Mara (Riverside)", ct);
        await EnsureIdentity("devon", "Devon (Hilltop)", ct);
        await EnsureIdentity("admin", "Co-op Coordinator", ct);

        await EnsureMembership(RiversideTenantId, "riley", ["steward", "member"], ct);
        await EnsureMembership(RiversideTenantId, "mara", ["member"], ct);
        await EnsureMembership(HilltopTenantId, "devon", ["steward", "member"], ct);
        await EnsureMembership(RiversideTenantId, "admin", ["steward", "admin"], ct);
        await EnsureMembership(HilltopTenantId, "admin", ["steward", "admin"], ct);

        logger.LogInformation("Ensured tenants ({Riverside}, {Hilltop}) and dev persona memberships.", RiversideTenantId, HilltopTenantId);
    }

    private static async Task EnsureIdentity(string id, string displayName, CancellationToken ct)
    {
        if (await Koan.Identity.Identity.Get(id, ct) is null)
        {
            await new Koan.Identity.Identity
            {
                Id = id,
                DisplayName = displayName,
                Status = IdentityStatus.Active
            }.Save(ct);
        }

        var keyHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)));
        var linkId = ExternalIdentityLink.KeyFor(id, "dev", keyHash);
        if (await ExternalIdentityLink.Get(linkId, ct) is null)
        {
            await new ExternalIdentityLink
            {
                Id = linkId,
                IdentityId = id,
                Provider = "dev",
                ProviderKeyHash = keyHash
            }.Save(ct);
        }
    }

    private static async Task EnsureMembership(string tenantId, string identityId, List<string> roles, CancellationToken ct)
    {
        var id = Membership.KeyFor(tenantId, identityId);
        if (await Membership.Get(id, ct) is not null) return;
        await new Membership
        {
            Id = id,
            TenantId = tenantId,
            IdentityId = identityId,
            Roles = roles
        }.Save(ct);
    }

    private static async Task SeedRiverside(ILogger logger, CancellationToken ct)
    {
        logger.LogInformation("Planting starter plots for Riverside Co-op.");

        var riley = await new Member { DisplayName = "Riley", Phone = "+1-555-0101" }.Save(ct);
        var mara = await new Member { DisplayName = "Mara", Phone = "+1-555-0102" }.Save(ct);
        var sage = await new Member { DisplayName = "Sage", Phone = "+1-555-0103" }.Save(ct);

        var bed1 = await new Plot { Name = "Bed 1", MemberId = riley.Id, Notes = "Morning sun—herbs and lettuces." }.Save(ct);
        var bed2 = await new Plot { Name = "Bed 2", MemberId = mara.Id, Notes = "Shade tolerant greens; rotate weekly." }.Save(ct);
        var bed3 = await new Plot { Name = "Bed 3", MemberId = sage.Id, Notes = "Tomatoes + peppers; dries out fastest." }.Save(ct);

        var s1 = await new Sensor
        {
            Id = "riverside-sensor-1",
            DisplayName = "Riverside Sensor 1",
            PlotId = bed1.Id,
            Capabilities = SensorCapabilities.SoilHumidity | SensorCapabilities.Temperature,
            LastSeenAt = DateTimeOffset.UtcNow.AddHours(-4)
        }.Save(ct);

        await new Sensor
        {
            Id = "riverside-sensor-2",
            DisplayName = "Riverside Sensor 2",
            PlotId = bed2.Id,
            Capabilities = SensorCapabilities.SoilHumidity | SensorCapabilities.Temperature,
            LastSeenAt = DateTimeOffset.UtcNow.AddHours(-3)
        }.Save(ct);

        var s3 = await new Sensor
        {
            Id = "riverside-sensor-3",
            DisplayName = "Riverside Sensor 3",
            PlotId = bed3.Id,
            Capabilities = SensorCapabilities.SoilHumidity | SensorCapabilities.Temperature,
            LastSeenAt = DateTimeOffset.UtcNow.AddHours(-1)
        }.Save(ct);

        await new Reading
        {
            SensorId = s1.Id,
            PlotId = bed1.Id,
            SoilHumidity = 28.5,
            TemperatureC = 23.8,
            SampledAt = DateTimeOffset.UtcNow.AddHours(-4)
        }.Save(ct);

        await new Reading
        {
            SensorId = s3.Id,
            PlotId = bed3.Id,
            SoilHumidity = 18.0,
            TemperatureC = 26.1,
            SampledAt = DateTimeOffset.UtcNow.AddHours(-2)
        }.Save(ct);

        await new Reading
        {
            SensorId = s3.Id,
            PlotId = bed3.Id,
            SoilHumidity = 17.2,
            TemperatureC = 25.7,
            SampledAt = DateTimeOffset.UtcNow.AddHours(-1)
        }.Save(ct);
    }

    private static async Task SeedHilltop(ILogger logger, CancellationToken ct)
    {
        logger.LogInformation("Planting starter plots for Hilltop Co-op.");

        var devon = await new Member { DisplayName = "Devon", Phone = "+1-555-0201" }.Save(ct);
        var nora = await new Member { DisplayName = "Nora", Phone = "+1-555-0202" }.Save(ct);

        var terraceA = await new Plot { Name = "Terrace A", MemberId = devon.Id, Notes = "South-facing sweet corn and basil." }.Save(ct);
        var terraceB = await new Plot { Name = "Terrace B", MemberId = nora.Id, Notes = "Raised strawberry beds." }.Save(ct);

        var h1 = await new Sensor
        {
            Id = "hilltop-sensor-1",
            DisplayName = "Hilltop Sensor 1",
            PlotId = terraceA.Id,
            Capabilities = SensorCapabilities.SoilHumidity | SensorCapabilities.Temperature,
            LastSeenAt = DateTimeOffset.UtcNow.AddHours(-2)
        }.Save(ct);

        var h2 = await new Sensor
        {
            Id = "hilltop-sensor-2",
            DisplayName = "Hilltop Sensor 2",
            PlotId = terraceB.Id,
            Capabilities = SensorCapabilities.SoilHumidity | SensorCapabilities.Temperature,
            LastSeenAt = DateTimeOffset.UtcNow.AddHours(-1)
        }.Save(ct);

        await new Reading
        {
            SensorId = h1.Id,
            PlotId = terraceA.Id,
            SoilHumidity = 31.4,
            TemperatureC = 22.0,
            SampledAt = DateTimeOffset.UtcNow.AddHours(-2)
        }.Save(ct);

        await new Reading
        {
            SensorId = h2.Id,
            PlotId = terraceB.Id,
            SoilHumidity = 29.0,
            TemperatureC = 21.5,
            SampledAt = DateTimeOffset.UtcNow.AddHours(-1)
        }.Save(ct);
    }
}
