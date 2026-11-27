using Koan.AI;
using Koan.Media;

namespace GardenCoop.Models;

public sealed class PosterAsset : MediaEntity;

[Prompt("Vibrant farmer's market chalkboard illustration for {Name}: {Description}, warm morning sunlight")]
public sealed class ProducePoster : AiImage<Produce>;

public sealed record MarketListing(
    string Headline,
    string Story,
    decimal SuggestedPriceUsd,
    string[] PairingIdeas);

public sealed record HarvestPackage(
    MarketListing Listing,
    JudgeVerdict Grounding,
    string PosterId);

public sealed class HarvestListingStudio : AiPlaybook<Produce, HarvestPackage>
{
    public static async Task<HarvestPackage> Run(Produce produce, CancellationToken ct = default)
    {
        var listing = await produce.Understand<MarketListing>(ct: ct);
        var check = await listing.Story.Verify(against: produce.Description, ct: ct);
        var poster = await ProducePoster.Render(produce, ct).SaveTo<PosterAsset>(ct: ct);
        return new HarvestPackage(listing, check, poster.Id);
    }
}

[Tools<Plot, Reading, Reminder, Produce>]
[Prompt("You are the co-op Garden Steward helping members prepare for Market Day using live garden plots, moisture readings, reminders, and harvest produce.")]
public sealed class GardenSteward : AiAgent, IConfiguredAi
{
    public static void Configure() => MaxSteps<GardenSteward>(4);
}
