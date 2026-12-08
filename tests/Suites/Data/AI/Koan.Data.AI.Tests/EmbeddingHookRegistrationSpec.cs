using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.Core;
using Koan.Data.AI.Attributes;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Data.AI.Tests;

/// <summary>
/// Regression: a <c>[Embedding]</c> entity deriving from the 1-arg <c>Entity&lt;T&gt;</c> must register
/// its embedding hooks at boot. <c>FindEntityBaseType</c> returns that 1-arg base, whose inherited static
/// <c>Events</c> property is only visible to reflection with <c>BindingFlags.FlattenHierarchy</c> — without
/// it, <c>AddKoan()</c> threw a <c>KoanBootException</c> ("does not have a static Events property") for
/// every <c>Entity&lt;T&gt;</c>-shaped <c>[Embedding]</c> type (surfaced by the S5.Recs Media dogfood, P2.1).
/// </summary>
[Collection(nameof(DataAiHostLifecycleCollection))]
public sealed class EmbeddingHookRegistrationSpec : IAsyncLifetime
{
    private IntegrationHost? _host;

    // T4: open the test's host flow in the constructor, so the host InitializeAsync builds joins it.
    private readonly IDisposable _hostFlow = Koan.Core.Hosting.App.AppHost.OpenFlow();

    public async ValueTask InitializeAsync()
    {
        _host = await KoanIntegrationHost.Configure()
            .WithSetting("Koan:Environment", "Test")
            .WithSetting("Koan:Data:Sources:Default:Adapter", "inmemory")
            // This assembly does not run Koan's generator, so the host declares the [Embedding] Entity it composes.
            .ConfigureServices(s => { s.AddLogging(); s.AddKoan(koan => koan.Data.Embedding<EmbeddingHookEntity>()); })
            .Start();
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null) await _host.DisposeAsync();
    }

    [Fact]
    public void Host_boots_with_an_Entity_T_shaped_embedding_entity()
    {
        // The host booted and AddKoan() closed the embedding hook for EmbeddingHookEntity (below) without throwing,
        // the FlattenHierarchy fix in Koan.Data.AI's registrar. The handler proves the hook path actually ran.
        _host!.Services.GetRequiredService<EmbeddingPlan>().Types.Should().Contain(typeof(EmbeddingHookEntity));
        _host.Services.GetRequiredService<IDataDiagnostics>()
            .GetLifecyclePlansSnapshot()
            .Single(info => info.EntityType.EndsWith(nameof(EmbeddingHookEntity), StringComparison.Ordinal))
            .HandlerCounts["after-upsert"].Should().Be(1);
    }
}

/// <summary>A 1-arg <see cref="Entity{TEntity}"/> with <c>[Embedding]</c> — the shape that exposed the bug.</summary>
[Embedding]
public sealed class EmbeddingHookEntity : Entity
{
    public string Text { get; set; } = "";
}
