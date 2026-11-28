using Koan.AI;
using Koan.Mcp;
using Koan.Media;

namespace GardenCoop.Models;

public class PosterAsset : MediaEntity
{
    public string? Title { get; set; }
    public string? Kind { get; set; }
}

[Prompt("Vibrant farmer's market chalkboard illustration for {Name}: {Description}, warm morning sunlight")]
public class ProducePoster : AiImage<Produce>;

public record CommunePosterIdea(
    string CommuneName,
    string Tagline,
    string VisualTheme);

[Prompt("Community farmer's market poster for {CommuneName} ('{Tagline}'): {VisualTheme}")]
public class CommunePoster : AiImage<CommunePosterIdea>;

public record MarketListing(
    string Headline,
    string Story,
    decimal SuggestedPriceUsd,
    string[] PairingIdeas);

public record HarvestPackage(
    MarketListing Listing,
    JudgeVerdict Grounding,
    string? PosterId);

[Mcp("Prepare a Market Day harvest listing, grounding check, and poster for a produce item")]
public class HarvestListingStudio : AiPlaybook<Produce, HarvestPackage>
{
    public override Task<HarvestPackage> ExecuteAsync(Produce produce, CancellationToken ct = default)
        => Run(produce, ct);

    public static async Task<HarvestPackage> Run(Produce produce, CancellationToken ct = default)
    {
        var listing = await AiPlaybook.Step(
            "Understand",
            token => produce.Understand<MarketListing>(ct: token),
            ct);
        var check = await AiPlaybook.Step(
            "Verify",
            token => listing.Story.Verify(against: produce.Description, ct: token),
            ct);

        var posterId = await AiPlaybook.Step<string?>(
            "ProducePoster",
            async token =>
            {
                try
                {
                    var poster = await ProducePoster.Render(produce, token).SaveTo(new PosterAsset
                    {
                        Name = $"{produce.Id}-{Guid.CreateVersion7():N}.png",
                        Title = produce.Name,
                        Kind = "produce"
                    }, token);
                    return poster.Id;
                }
                catch (InvalidOperationException)
                {
                    // Text-only runtimes still complete listing synthesis and ONNX grounding.
                    return null;
                }
            },
            ct);

        return new HarvestPackage(listing, check, posterId);
    }
}

[Tools<Plot, Reading, Reminder, Produce>]
[Prompt("You are the co-op Garden Steward helping members prepare for Market Day using live garden plots, moisture readings, reminders, and harvest produce.")]
public class GardenSteward : AiAgent, IConfiguredAi
{
    public static void Configure() => MaxSteps<GardenSteward>(6);
}
