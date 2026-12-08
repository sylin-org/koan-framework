using AwesomeAssertions;
using Koan.AI;
using Koan.AI.Contracts.Models;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.AI;
using Koan.Data.AI.Attributes;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Media;
using Koan.Storage.Connector.Local;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Data.AI.Tests;

[Collection(nameof(DataAiHostLifecycleCollection))]
public sealed class UnderstandAndMediaPipelineSpec : IAsyncLifetime
{
    private IntegrationHost? _host;
    private readonly IDisposable _hostFlow = AppHost.OpenFlow();
    private string _storageRoot = "";
    private string? _lastUnderstandInput;
    private byte[]? _lastUnderstandMediaBytes;

    public async ValueTask InitializeAsync()
    {
        _storageRoot = Path.Combine(Path.GetTempPath(), "koan-data-ai-understand-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_storageRoot);

        _host = await KoanIntegrationHost.Configure()
            .WithSetting("Koan:Environment", "Test")
            .WithSetting("Koan:Data:Sources:Default:Adapter", "inmemory")
            .WithSetting("Koan:Data:VectorDefaults:DefaultProvider", "inmemory")
            .WithSetting("Koan:Data:AI:EmbeddingWorker:Enabled", "false")
            .WithSetting("Koan:Storage:DefaultProfile", "default")
            .WithSetting("Koan:Storage:Providers:Local:BasePath", _storageRoot)
            .WithSetting("Koan:Storage:Profiles:default:Provider", "local")
            .WithSetting("Koan:Storage:Profiles:default:Container", "media")
            .ConfigureServices(services =>
            {
                services.AddKoan(koan =>
                {
                    koan.Data.Embedding<TestPhoto>().MediaAnalysis<TestPhoto>();
                    koan.Data.Source("Default").Vector<TestPhoto>(space => space
                        .Name("test-photos")
                        .Dimensions(384)
                        .Metric(VectorMetric.Cosine)
                        .Visibility(VectorVisibility.Session));
                });
                services.AddInMemoryAi(ai => ai
                    .StubChat(req =>
                    {
                        var lastUser = req.Messages.LastOrDefault(m => m.Role == "user");
                        _lastUnderstandInput = lastUser?.Content;
                        _lastUnderstandMediaBytes = lastUser?.Parts?.Select(p => p.Data).OfType<byte[]>().FirstOrDefault(b => b.Length > 0);

                        var schemaName = req.Options?.ResponseSchemaName;
                        if (string.Equals(schemaName, nameof(OrderDigest), StringComparison.OrdinalIgnoreCase))
                        {
                            return """{"summary":"Order processed cleanly","riskLevel":"Low"}""";
                        }

                        if (string.Equals(schemaName, nameof(PhotoCritique), StringComparison.OrdinalIgnoreCase))
                        {
                            return """{"caption":"Golden sunset over calm ocean waves","tags":["sunset","ocean","golden"]}""";
                        }

                        return "{}";
                    })
                    .StubImage([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]));
            })
            .Start();

        AppHost.Bind(_host.Services);
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }

        try
        {
            if (Directory.Exists(_storageRoot))
            {
                Directory.Delete(_storageRoot, recursive: true);
            }
        }
        catch
        {
            // Ignore temp cleanup errors
        }
    }

    [Fact]
    public async Task Entity_Understand_strips_Classified_Pii_and_Secret_fields_recursively()
    {
        var order = new SensitiveOrder
        {
            OrderCode = "ORD-42",
            Notes = "Deliver to loading dock B",
            PrivateApiKey = "sk-live-secret-token-999",
            Customer = new SensitiveCustomer
            {
                DisplayName = "Ada Lovelace",
                Email = "ada@secret-pii-domain.example",
                Phone = "+1-555-0199"
            },
            Contacts =
            [
                new SensitiveContact { Role = "Billing", Ssn = "123-45-6789" }
            ]
        };

        var digest = await order.Understand<OrderDigest>();

        digest.Summary.Should().Be("Order processed cleanly");
        digest.RiskLevel.Should().Be("Low");

        _lastUnderstandInput.Should().NotBeNull();
        _lastUnderstandInput.Should().Contain("ORD-42");
        _lastUnderstandInput.Should().Contain("Deliver to loading dock B");
        _lastUnderstandInput.Should().Contain("Ada Lovelace");
        _lastUnderstandInput.Should().Contain("Billing");

        _lastUnderstandInput.Should().NotContain("sk-live-secret-token-999");
        _lastUnderstandInput.Should().NotContain("ada@secret-pii-domain.example");
        _lastUnderstandInput.Should().NotContain("+1-555-0199");
        _lastUnderstandInput.Should().NotContain("123-45-6789");
    }

    [Fact]
    public async Task Understand_attribute_and_dotted_Embed_template_run_on_MediaEntity_upload_and_enable_semantic_search()
    {
        var sampleBytes = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10 };
        var photo = await TestPhoto.Upload(new MemoryStream(sampleBytes), "harbor.jpg", "image/jpeg");

        photo.Critique.Should().NotBeNull();
        photo.Critique!.Caption.Should().Be("Golden sunset over calm ocean waves");
        photo.Critique.Tags.Should().Equal("sunset", "ocean", "golden");
        _lastUnderstandMediaBytes.Should().Equal(sampleBytes,
            "ExtractBytes must read real bytes from MediaEntity storage via IStorageObject.ReadAllBytes");

        photo.Title = "Harbor Dusk";
        await photo.Save();

        var embeddedText = EmbeddingMetadata.Resolve<TestPhoto>().BuildEmbeddingText(photo);
        embeddedText.Should().Be("Harbor Dusk. Golden sunset over calm ocean waves sunset, ocean, golden");

        var hits = await TestPhoto.Ai.Search("golden sunset ocean");
        hits.Should().ContainSingle(p => p.Id == photo.Id);
    }

    [Fact]
    public async Task AiImage_Render_SaveTo_MediaEntity_persists_bytes_and_runs_understand_and_embed_pipeline()
    {
        var saved = await PosterArt.Render(new PosterRequest("Northern Lights")).SaveTo<TestPhoto>("aurora.png");

        saved.Should().NotBeNull();
        saved.Name.Should().Be("aurora.png");
        saved.ContentType.Should().Be("image/png");
        saved.Critique.Should().NotBeNull();
        saved.Critique!.Caption.Should().Be("Golden sunset over calm ocean waves");

        var loadedBytes = await saved.ReadAllBytes();
        loadedBytes.Should().Equal([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        var target = new TestPhoto { Title = "Custom Poster" };
        var updated = await PosterArt.Render(new PosterRequest("Fjord")).SaveTo(target);
        updated.Id.Should().Be(target.Id);
        updated.Title.Should().Be("Custom Poster");
        updated.Critique.Should().NotBeNull();
    }

    [Fact]
    public void EmbeddingMetadata_rejects_dotted_template_referencing_Classified_property()
    {
        var act = () => EmbeddingMetadata.Resolve<ClassifiedDottedTemplateEntity>();

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*privileged/classified*Email*");
    }

    public sealed record PosterRequest(string Subject);

    [Prompt("Paint a scenic poster of {Subject}")]
    public sealed class PosterArt : AiImage<PosterRequest>;

    public sealed record OrderDigest(string Summary, string RiskLevel);

    public sealed class SensitiveOrder : Entity
    {
        public string OrderCode { get; set; } = "";
        public string Notes { get; set; } = "";

        [Secret]
        public string PrivateApiKey { get; set; } = "";

        public SensitiveCustomer Customer { get; set; } = new();
        public List<SensitiveContact> Contacts { get; set; } = [];
    }

    public sealed class SensitiveCustomer
    {
        public string DisplayName { get; set; } = "";

        [Pii]
        public string Email { get; set; } = "";

        [Pii]
        public string Phone { get; set; } = "";
    }

    public sealed class SensitiveContact
    {
        public string Role { get; set; } = "";

        [Pii]
        public string Ssn { get; set; } = "";
    }

    public sealed record PhotoCritique(string Caption, string[] Tags);

    [Understand<PhotoCritique>(Async = false)]
    [Embed("{Title}. {Critique.Caption} {Critique.Tags}", Dimensions = 384)]
    public sealed class TestPhoto : MediaEntity
    {
        public string Title { get; set; } = "";
        public PhotoCritique? Critique { get; set; }
    }

    // Invalid on purpose, so it stays private: a private nested type is outside Entity discovery, and a discoverable
    // Entity with this declaration would refuse every host this assembly composes.
    [Embed("{Title} {Customer.Email}")]
    private sealed class ClassifiedDottedTemplateEntity : Entity
    {
        public string Title { get; set; } = "";
        public SensitiveCustomer Customer { get; set; } = new();
    }
}
