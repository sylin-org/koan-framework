using System;
using System.Collections.Generic;
using System.IO;
using Koan.Data.AdapterSurface.TestKit;
using Koan.Testing.Containers;
using Koan.Testing.Integration;
using Xunit;
using Koan.Testing.Shared;

namespace Koan.Data.Connector.Json.Tests.Specs;

/// <summary>
/// JSON's record-plane conformance suite: derives Data's single conformance class over the primitive JSON store.
/// </summary>
public sealed class JsonConformance(JsonFixture fixture, ITestOutputHelper output)
    : DataAdapterConformance<JsonFixture>(fixture, output), IDisposable
{
    private readonly KoanTestFolder _conf = new("koan-conf");

    public void Dispose() => _conf.Dispose();

    protected override IEnumerable<KeyValuePair<string, string?>> RoutedSourceSettings() => new Dictionary<string, string?>
    {
        ["Koan:Data:Sources:conformance_a:Adapter"] = "json",
        ["Koan:Data:Sources:conformance_a:json:DirectoryPath"] = ConformanceDir("a"),
        ["Koan:Data:Sources:conformance_b:Adapter"] = "json",
        ["Koan:Data:Sources:conformance_b:json:DirectoryPath"] = ConformanceDir("b"),
    };

    protected override void Point(KoanIntegrationHost.Builder host, int port, string credential)
        => host.WithSettings(Fixture.SettingsForBoot());

    protected override void PointUnreachable(KoanIntegrationHost.Builder host, int port, string credential)
        => host.WithSettings(new Dictionary<string, string?>
        {
            ["Koan:Environment"] = "Test",
            ["Koan:Data:Sources:Default:Adapter"] = "json",
            ["Koan:Data:Json:DirectoryPath"] = Path.Combine(UnreachableAnchorFile(), $"p-{port}"),
        });

    private string UnreachableAnchorFile()
    {
        var dir = _conf.Path;
        Directory.CreateDirectory(dir);
        var anchor = Path.Combine(dir, "json-unreachable-anchor.txt");
        if (!File.Exists(anchor)) File.WriteAllText(anchor, "anchor");
        return anchor;
    }

    private string ConformanceDir(string slot)
    {
        var dir = Path.Combine(_conf.Path, Guid.CreateVersion7().ToString("n") + "-" + slot);
        Directory.CreateDirectory(dir);
        return dir;
    }
}
