using Koan.AI;
using Koan.Mcp;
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
    string? PosterId);

[Mcp("Prepare a Market Day harvest listing, grounding check, and poster for a produce item")]
public sealed class HarvestListingStudio : AiPlaybook<Produce, HarvestPackage>
{
    public override Task<HarvestPackage> ExecuteAsync(Produce produce, CancellationToken ct = default)
        => Run(produce, ct);

    public static async Task<HarvestPackage> Run(Produce produce, CancellationToken ct = default)
    {
        var listing = await produce.Understand<MarketListing>(ct: ct);
        var check = await listing.Story.Verify(against: produce.Description, ct: ct);

        string? posterId = null;
        try
        {
            var poster = await ProducePoster.Render(produce, ct).SaveTo<PosterAsset>(ct: ct);
            posterId = poster.Id;
        }
        catch (InvalidOperationException)
        {
            // Text-only runtimes (e.g. Ollama without ComfyUI/Gemini/OpenAI) still complete listing + ONNX grounding.
        }

        return new HarvestPackage(listing, check, posterId);
    }
}

[Tools<Plot, Reading, Reminder, Produce>]
[Prompt("You are the co-op Garden Steward helping members prepare for Market Day using live garden plots, moisture readings, reminders, and harvest produce.")]
public sealed class GardenSteward : AiAgent, IConfiguredAi
{
    public static void Configure() => MaxSteps<GardenSteward>(4);
}
