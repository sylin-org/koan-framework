using System;
using System.Collections.Generic;
using System.IO;
using Koan.Data.AdapterSurface.TestKit;
using Koan.Testing.Containers;
using Koan.Testing.Integration;
using Xunit;

namespace Koan.Data.Connector.Json.Tests.Specs;

/// <summary>
/// JSON's record-plane conformance suite: derives Data's single conformance class over the primitive JSON store.
/// </summary>
public sealed class JsonConformance(JsonFixture fixture, ITestOutputHelper output)
    : DataAdapterConformance<JsonFixture>(fixture, output)
{
    protected override IEnumerable<KeyValuePair<string, string?>> RoutedSourceSettings() => new Dictionary<string, string?>
    {
        ["Koan:Data:Sources:conformance_a:Adapter"] = "json",
        ["Koan:Data:Sources:conformance_a:json:DirectoryPath"] = ConformanceDir("a"),
        ["Koan:Data:Sources:conformance_b:Adapter"] = "json",
        ["Koan:Data:Sources:conformance_b:json:DirectoryPath"] = ConformanceDir("b"),
    };

    protected override void Point(KoanIntegrationHost.Builder host, int port, string credential)
        => host.WithSettings(Fixture.SettingsForBoot());

    private static string ConformanceDir(string slot)
    {
        var dir = Path.Combine(Path.GetTempPath(), "koan-aodb-conf", Guid.CreateVersion7().ToString("n") + "-" + slot);
        Directory.CreateDirectory(dir);
        return dir;
    }
}
