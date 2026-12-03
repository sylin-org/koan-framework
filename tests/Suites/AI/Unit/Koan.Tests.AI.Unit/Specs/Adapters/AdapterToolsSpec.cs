using System.Text.Json;
using System.Text.Json.Nodes;
using Koan.AI;
using Koan.AI.Adapters;
using Koan.AI.Catalog;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.Core.Failures;

namespace Koan.Tests.AI.Unit.Specs.Adapters;

/// <summary>
/// The layer's adapter tools that AI6 lands with Anthropic as their first user: Ai§5 T6 (<see cref="VendorOptionsOverlay"/>),
/// T7 (<see cref="AiMedia"/>), and Ai§3 Model (<see cref="AiModelCatalog.Resolve"/>).
/// </summary>
[Trait("Category", "Unit")]
public sealed class AdapterToolsSpec
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    [Fact]
    public void Overlay_replaces_merges_objects_and_removes_on_null()
    {
        var payload = new JsonObject
        {
            ["model"] = "m",
            ["temperature"] = 0.2,
            ["top_p"] = 0.9,
            ["output_config"] = new JsonObject { ["format"] = new JsonObject { ["type"] = "json_schema" } }
        };

        VendorOptionsOverlay.Apply(payload, Vendor("""{"temperature":0.7,"top_p":null,"output_config":{"effort":"low"}}"""), "spec");

        payload["temperature"]!.GetValue<double>().Should().Be(0.7);
        payload.ContainsKey("top_p").Should().BeFalse("a null vendor option removes the member");
        payload["output_config"]!["format"]!["type"]!.GetValue<string>().Should().Be("json_schema", "an object merges member by member");
        payload["output_config"]!["effort"]!.GetValue<string>().Should().Be("low");
    }

    [Theory]
    [InlineData("model")]
    [InlineData("stream")]
    [InlineData("system")]
    public void Overlay_refuses_a_protected_key_before_anything_is_sent(string key)
    {
        var payload = new JsonObject { ["model"] = "m" };

        var refused = () => VendorOptionsOverlay.Apply(payload, Vendor($$"""{"{{key}}":"x"}"""), "spec", "system");

        refused.Should().Throw<AdapterFailureException>()
            .Where(static failure => failure.Kind == AdapterFailureKind.InvalidRequest && failure.Message.Contains("cannot be overridden"));
        payload["model"]!.GetValue<string>().Should().Be("m");
    }

    [Fact]
    public void Media_sniffs_bytes_whose_type_is_missing_or_generic()
    {
        var media = AiMedia.Of(new AiMessagePart { Type = "file", Data = Png, MimeType = "application/octet-stream", FileName = "a.png" })!;

        media.Kind.Should().Be(AiMediaKind.Image);
        media.MimeType.Should().Be("image/png");
        media.Base64.Should().Be(Convert.ToBase64String(Png));
        media.Label.Should().Be("a.png");
    }

    [Fact]
    public void Media_reads_a_data_uri_and_passes_a_url_through()
    {
        var inline = AiMedia.Of(new AiMessagePart { Type = "image", Data = $"data:image/webp;base64,{Convert.ToBase64String(Png)}" })!;
        inline.MimeType.Should().Be("image/webp", "the data URI's declared type wins over the sniffed one");
        inline.Bytes.ToArray().Should().Equal(Png);

        var linked = AiMedia.Of(new AiMessagePart { Type = "image", Data = "https://example.test/cat.png" })!;
        linked.Kind.Should().Be(AiMediaKind.Image);
        linked.Url.Should().Be(new Uri("https://example.test/cat.png"));
        linked.Bytes.IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void Media_reads_base64_on_an_image_part_text_on_a_file_part_and_nothing_on_conversation_parts()
    {
        AiMedia.Of(new AiMessagePart { Type = "image", Data = Convert.ToBase64String(Png) })!.Bytes.ToArray().Should().Equal(Png);

        var text = AiMedia.Of(new AiMessagePart { Type = "file", Data = "a,b", FileName = "rows.csv" })!;
        text.Kind.Should().Be(AiMediaKind.Text);
        text.Text.Should().Be("--- rows.csv ---\na,b");

        AiMedia.Of(new AiMessagePart { Type = "text", Text = "hi" }).Should().BeNull();
        AiMedia.Of(new AiMessagePart { Type = "tool-result", Text = "{}" }).Should().BeNull();
    }

    [Fact]
    public void Model_the_request_names_wins_else_the_default_for_the_verb_else_none()
    {
        var provider = new Provider(new Dictionary<AiVerb, string> { [AiVerb.Chat] = " chat-default " });

        AiModelCatalog.Resolve(provider, AiVerb.Chat, " named ").Should().Be("named");
        AiModelCatalog.Resolve(provider, AiVerb.Chat, null).Should().Be("chat-default");
        AiModelCatalog.Resolve(provider, AiVerb.Embed, null).Should().BeNull("a source with no default for the verb answers with its own");
    }

    private static Dictionary<string, JsonElement> Vendor(string json)
        => JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

    private sealed class Provider(IReadOnlyDictionary<AiVerb, string> defaults) : IAiProvider
    {
        public string Id => "spec";
        public string Name => "spec";
        public string Type => "spec";
        public AiProfile Ai { get; } = new() { Transport = AiTransport.Local, DefaultModels = defaults };
    }
}
