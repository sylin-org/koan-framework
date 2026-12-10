using AwesomeAssertions;
using Koan.Classification.Tests.Support;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Tenancy;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Koan.Classification.Tests;

/// <summary>
/// SEC-0045 §1: a declaration that demands encryption at rest needs a realization. A host whose Entities declare a
/// classified member and that registers no field-transform contributor refuses to start, naming the Entity, the member
/// and the correction; with Koan.Classification referenced the same Entities start and save.
/// </summary>
public sealed class ClassifiedRealizationSpec
{
    [HostScoped]
    public sealed class Dossier : Entity
    {
        [Pii] public string Holder { get; set; } = "";
        public string Ward { get; set; } = "";
    }

    [Fact]
    public async Task A_production_host_with_a_classified_member_and_no_realization_refuses_to_start_and_names_the_correction()
    {
        var root = Path.Combine(Path.GetTempPath(), "Koan-Classification-" + Guid.CreateVersion7().ToString("n"));
        Directory.CreateDirectory(root);
        Exception? failure = null;
        try
        {
            await using var host = await KoanIntegrationHost.Configure()
                .WithEnvironment("Production")
                .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
                {
                    ["Koan:Environment"] = "Production",
                    ["Koan:Data:Sources:Default:Adapter"] = "sqlite",
                    ["Koan:Data:Sqlite:ConnectionString"] = $"Data Source={Path.Combine(root, "refused.db")}",
                })
                .ConfigureServices(services =>
                {
                    // A non-local key provider, so the only Production refusal left is the missing realization.
                    services.AddSingleton<Koan.Classification.IClassificationKeyProvider, DurableKeys>();
                    services.AddKoan();
                    // The host as it is composed without the Classification package: no realization.
                    services.RemoveAll<IFieldTransformContributor>();
                })
                .Start(TestContext.Current.CancellationToken);
        }
        catch (Exception error)
        {
            failure = error;
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* best-effort cleanup */ }
        }

        failure.Should().NotBeNull("in Production an encrypt-at-rest declaration with no realization must refuse the host");
        var message = Flatten(failure!);
        message.Should().Contain("SEC-0045")
            .And.Contain(typeof(Dossier).FullName!)
            .And.Contain($"member '{nameof(Dossier.Holder)}'")
            .And.Contain("Sylin.Koan.Classification");
    }

    [Fact]
    public async Task A_host_with_a_classified_member_and_the_classification_realization_starts_and_saves()
    {
        await using var fx = await ClassificationRuntimeFixture.Create();
        using var scope = AppHost.PushScope(fx.Services);

        var saved = await new Dossier { Holder = "Grace Hopper", Ward = "4-East" }.Save(TestContext.Current.CancellationToken);
        var loaded = await Dossier.Get(saved.Id, TestContext.Current.CancellationToken);

        loaded!.Holder.Should().Be("Grace Hopper");
    }

    private sealed class DurableKeys : Koan.Classification.IClassificationKeyProvider
    {
        private readonly Koan.Classification.ClassificationDataKey _key = new("durable", new byte[32]);
        public Koan.Classification.ClassificationDataKey GetActiveKey(string scope) => _key;
        public Koan.Classification.ClassificationDataKey GetForDecrypt(string keyId, string scope) => _key;
    }

    private static string Flatten(Exception error)
    {
        var messages = new List<string>();
        var pending = new Stack<Exception>();
        pending.Push(error);
        while (pending.TryPop(out var current))
        {
            messages.Add(current.Message);
            if (current is AggregateException aggregate)
                foreach (var inner in aggregate.InnerExceptions) pending.Push(inner);
            else if (current.InnerException is { } inner)
                pending.Push(inner);
        }

        return string.Join(Environment.NewLine, messages);
    }
}
