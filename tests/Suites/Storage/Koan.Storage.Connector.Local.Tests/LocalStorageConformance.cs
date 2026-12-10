using Koan.Storage.Connector.Local.Infrastructure;
using Koan.Storage.TestKit;
using Koan.Testing.Integration;

namespace Koan.Storage.Connector.Local.Tests;

/// <summary>
/// The storage kit on Local, rooted in a directory of its own. Local reaches nothing over a network, so core's probe
/// specs find no probe and the credential it is handed is never taken.
/// </summary>
public sealed class LocalStorageConformance : StorageProviderConformance
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "koan-local-kit-" + Guid.NewGuid().ToString("N"));

    protected override string Store => LocalStorageConstants.ProviderName;

    protected override void Configure(KoanIntegrationHost.Builder host) => Point(host, 0, "");

    protected override void Point(KoanIntegrationHost.Builder host, int port, string credential)
        => host.WithSetting($"{LocalStorageConstants.Configuration.Section}:{LocalStorageConstants.Configuration.Keys.BasePath}", _root);

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
