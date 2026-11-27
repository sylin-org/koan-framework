using GardenCoop.Models;
using Koan.Data.Core;
using Koan.Tenancy;
using Microsoft.Extensions.Logging;

namespace GardenCoop.Infrastructure;

internal static class ProduceCatalog
{
    public static async Task EnsureStarterListings(ILogger logger, CancellationToken ct = default)
    {
        using (Tenant.Use(GardenSeeder.RiversideTenantId))
        {
            if (await Produce.Count == 0)
            {
                Produce[] riverside =
                {
                    new() { Id = "heirloom-tomatoes", Name = "Heirloom Tomatoes", Category = "Vegetables",   Description = "Ripe red beefsteak tomatoes, vine-grown and sun-warmed." },
                    new() { Id = "crisp-lettuce",     Name = "Crisp Lettuce",     Category = "Vegetables",   Description = "Fresh green romaine and butterhead heads, harvested at dawn." },
                    new() { Id = "wild-blueberries",  Name = "Wild Blueberries",  Category = "Fruit",        Description = "Tart-sweet blue berries picked from the hedgerow." },
                    new() { Id = "free-range-eggs",   Name = "Free-range Eggs",   Category = "Dairy & Eggs", Description = "Pasture-raised hen eggs with deep orange yolks." },
                    new() { Id = "raw-honey",         Name = "Raw Honey",         Category = "Pantry",       Description = "Unfiltered wildflower honey from the co-op's own hives." },
                };

                logger.LogInformation("Planting {Count} starter produce listings for Riverside Co-op.", riverside.Length);
                await riverside.Save(ct);
            }
        }

        using (Tenant.Use(GardenSeeder.HilltopTenantId))
        {
            if (await Produce.Count == 0)
            {
                Produce[] hilltop =
                {
                    new() { Id = "hilltop-sweet-corn",   Name = "Hilltop Sweet Corn",   Category = "Vegetables", Description = "Golden bi-color sweet corn picked before noon." },
                    new() { Id = "hilltop-basil",        Name = "Genovese Basil",       Category = "Herbs",      Description = "Fragrant sweet basil bunches grown beside the south wall." },
                    new() { Id = "hilltop-strawberries", Name = "Alpine Strawberries",  Category = "Fruit",      Description = "Small aromatic red berries from the raised terrace beds." },
                };

                logger.LogInformation("Planting {Count} starter produce listings for Hilltop Co-op.", hilltop.Length);
                await hilltop.Save(ct);
            }
        }
    }
}
