using Koan.AI;
using Koan.Mcp;
using Koan.Media;

namespace GardenCoop.Models;

public sealed class PosterAsset : MediaEntity
{
    public string? Title { get; set; }
    public string? Kind { get; set; }
}

[Prompt("Vibrant farmer's market chalkboard illustration for {Name}: {Description}, warm morning sunlight")]
public sealed class ProducePoster : AiImage<Produce>;

public sealed record CommunePosterIdea(
    string CommuneName,
    string Tagline,
    string VisualTheme);

[Prompt("Community farmer's market poster for {CommuneName} ('{Tagline}'): {VisualTheme}")]
public sealed class CommunePoster : AiImage<CommunePosterIdea>;

public sealed record MarketListing(
    string Headline,
    string Story,
    decimal SuggestedPriceUsd,
    string[] PairingIdeas);

public sealed record HarvestPackage(
    MarketListing Listing,
    JudgeVerdict Grounding,
    string? PosterId,
    string? PosterRoutingNote = null);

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
        string? posterRoutingNote = null;
        try
        {
            var poster = await ProducePoster.Render(produce, ct).SaveTo(new PosterAsset
            {
                Name = $"{produce.Id}-{Guid.NewGuid().ToString("N")[..8]}.png",
                Title = produce.Name,
                Kind = "produce"
            }, ct);
            posterId = poster.Id;
        }
        catch (InvalidOperationException)
        {
            // Text-only runtimes (e.g. Ollama without ComfyUI/Gemini/OpenAI) still complete listing + ONNX grounding.
            posterRoutingNote = "Active AI Brain handles Understand & Verify, while Imagine requires an ImageOut provider (set GEMINI_API_KEY for Nano Banana, OPENAI_API_KEY for gpt-image-1, or start ComfyUI on :8188 — Koan routes Imagine automatically with zero code changes).";
        }

        return new HarvestPackage(listing, check, posterId, posterRoutingNote);
    }
}

[Tools<Plot, Reading, Reminder, Produce>]
[Prompt("You are the co-op Garden Steward helping members prepare for Market Day using live garden plots, moisture readings, reminders, and harvest produce.")]
public sealed class GardenSteward : AiAgent, IConfiguredAi
{
    public static void Configure() => MaxSteps<GardenSteward>(6);
}
