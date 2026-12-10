using Koan.Storage.Connector.Local.Infrastructure;
using Koan.Storage.TestKit;
using Koan.Testing.Integration;

namespace Koan.Storage.Catalogue.Tests;

/// <summary>
/// The storage kit on Local with the Entity catalogue of instances kept (InMemory data, whose default source serves):
/// every write, delete and listing goes through the catalogue, and nothing an application sees changes.
/// </summary>
public sealed class CataloguedLocalConformance : StorageProviderConformance
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "koan-catalogue-kit-" + Guid.NewGuid().ToString("N"));

    protected override string Store => LocalStorageConstants.ProviderName;

    protected override void Configure(KoanIntegrationHost.Builder host) => Point(host, 0, "");

    protected override void Point(KoanIntegrationHost.Builder host, int port, string credential)
        => host.WithSetting("Koan:Data:Sources:Default:Adapter", "inmemory")
            .WithSetting($"{LocalStorageConstants.Configuration.Section}:{LocalStorageConstants.Configuration.Keys.BasePath}", _root);

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
